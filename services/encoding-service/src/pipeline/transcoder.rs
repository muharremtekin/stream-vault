use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU32, Ordering};
use std::time::Duration;

use futures::future::try_join_all;
use tokio::io::{AsyncBufReadExt, BufReader};
use tokio::sync::Semaphore;
use tracing::info;

use crate::config::EncodingConfig;
use crate::domain::profile::EncodingProfile;
use crate::domain::status::JobStatus;
use crate::error::{EncodingError, Result};
use crate::store::{self, JobStore};

use super::{stderr_tail, TranscodeResult, VideoMetadata};

pub struct Transcoder {
    ffmpeg_path: String,
    temp_dir: PathBuf,
    /// Shared by all jobs, so that together they stay within the memory limit
    /// of the container.
    ffmpeg_slots: Semaphore,
    ffmpeg_timeout: Duration,
}

impl Transcoder {
    pub fn new(config: &EncodingConfig) -> Self {
        Self {
            ffmpeg_path: config.ffmpeg_path.clone(),
            temp_dir: PathBuf::from(&config.temp_dir),
            ffmpeg_slots: Semaphore::new(config.max_concurrent_ffmpeg),
            ffmpeg_timeout: Duration::from_secs(config.ffmpeg_timeout_secs),
        }
    }

    /// Transcode source video into HLS segments for all target qualities.
    /// Runs profiles in parallel, updating progress in the job store as each
    /// quality reports FFmpeg progress.
    ///
    /// Progress is mapped to the 15%–75% range (60% budget split across qualities).
    #[tracing::instrument(skip_all, fields(job_id = %job_id, qualities = metadata.target_qualities.len()))]
    pub async fn transcode_all(
        &self,
        source_path: &Path,
        job_id: &str,
        metadata: &VideoMetadata,
        store: &JobStore,
    ) -> Result<Vec<TranscodeResult>> {
        // Shared progress slots: one AtomicU32 per quality (0–100 each).
        // Each parallel FFmpeg run writes its own slot; aggregate is computed
        // from the average of all slots mapped to the 15%–75% range.
        let progress_slots: Vec<AtomicU32> = metadata
            .target_qualities
            .iter()
            .map(|_| AtomicU32::new(0))
            .collect();

        let mut transcodes = Vec::new();
        for (qi, quality) in metadata.target_qualities.iter().enumerate() {
            let output_dir = self.temp_dir.join(job_id).join(quality.as_str());
            tokio::fs::create_dir_all(&output_dir).await?;

            let transcode = transcode_quality(
                &self.ffmpeg_path,
                source_path,
                output_dir,
                EncodingProfile::for_quality(*quality),
                metadata.duration_secs,
                store,
                job_id,
                qi,
                &progress_slots,
            );
            transcodes.push(async move {
                let _permit =
                    self.ffmpeg_slots.acquire().await.map_err(|e| {
                        EncodingError::Transcode(format!("semaphore closed: {}", e))
                    })?;

                tokio::time::timeout(self.ffmpeg_timeout, transcode)
                    .await
                    .unwrap_or_else(|_| {
                        Err(EncodingError::TranscodeTimeout(format!(
                            "{} transcode did not finish in {:?}",
                            quality.as_str(),
                            self.ffmpeg_timeout
                        )))
                    })
            });
        }

        // Not spawned on purpose: the first error, or dropping this job, drops
        // the other transcodes too, and kill_on_drop ends their ffmpeg.
        try_join_all(transcodes).await
    }
}

async fn transcode_quality(
    ffmpeg_path: &str,
    source_path: &Path,
    output_dir: PathBuf,
    profile: EncodingProfile,
    duration_secs: f64,
    store: &JobStore,
    job_id: &str,
    quality_index: usize,
    progress_slots: &[AtomicU32],
) -> Result<TranscodeResult> {
    let quality_name = profile.quality.as_str();
    let playlist_path = output_dir.join("playlist.m3u8");
    let segment_pattern = output_dir.join("segment_%03d.ts");

    let video_bitrate = format!("{}k", profile.video_bitrate_kbps);
    let max_rate = format!("{}k", (profile.video_bitrate_kbps as f64 * 1.1) as i32);
    let buf_size = format!("{}k", profile.video_bitrate_kbps * 2);
    let audio_bitrate = format!("{}k", profile.audio_bitrate_kbps);
    let scale_filter = format!(
        "scale={}:{}:force_original_aspect_ratio=decrease,pad={}:{}:(ow-iw)/2:(oh-ih)/2",
        profile.width, profile.height, profile.width, profile.height
    );
    let hls_time = profile.segment_duration_secs.to_string();

    info!(quality = %quality_name, "starting transcode");

    let mut child = tokio::process::Command::new(ffmpeg_path)
        .args([
            "-i",
            source_path.to_str().unwrap_or_default(),
            "-c:v",
            "libx264",
            "-b:v",
            &video_bitrate,
            "-maxrate",
            &max_rate,
            "-bufsize",
            &buf_size,
            "-vf",
            &scale_filter,
            "-c:a",
            "aac",
            "-b:a",
            &audio_bitrate,
            "-ar",
            "48000",
            "-preset",
            "medium",
            "-profile:v",
            "main",
            "-level",
            "4.0",
            "-f",
            "hls",
            "-hls_time",
            &hls_time,
            "-hls_list_size",
            "0",
            "-hls_segment_type",
            "mpegts",
            "-hls_segment_filename",
            segment_pattern.to_str().unwrap_or_default(),
            "-progress",
            "pipe:1",
            "-y",
            playlist_path.to_str().unwrap_or_default(),
        ])
        .stdout(std::process::Stdio::piped())
        .stderr(std::process::Stdio::piped())
        // Kill the ffmpeg process if the future is dropped (e.g. on shutdown).
        .kill_on_drop(true)
        .spawn()
        .map_err(|e| EncodingError::Transcode(format!("failed to start ffmpeg: {}", e)))?;

    // Parse progress from stdout and update job store in real-time.
    // Each quality writes its own slot (0–100); aggregate progress across
    // all parallel qualities is mapped to the 15%–75% overall range.
    let stdout = child.stdout.take();
    let total_duration_us = (duration_secs * 1_000_000.0) as u64;

    let read_progress = async {
        if let Some(stdout) = stdout {
            let reader = BufReader::new(stdout);
            let mut lines = reader.lines();
            let mut last_logged_decile: u32 = 0;

            while let Ok(Some(line)) = lines.next_line().await {
                if let Some(time_str) = line.strip_prefix("out_time_us=") {
                    if let Ok(out_time_us) = time_str.trim().parse::<u64>() {
                        if total_duration_us > 0 {
                            let pct =
                                (out_time_us as f64 / total_duration_us as f64 * 100.0).min(100.0);
                            let decile = pct as u32 / 10;

                            // Write this quality's progress to its slot
                            if let Some(slot) = progress_slots.get(quality_index) {
                                slot.store(pct as u32, Ordering::Relaxed);
                            }

                            // Update store every ~10% per quality
                            if decile > last_logged_decile {
                                // Aggregate: average of all qualities → map to 15%–75%
                                let avg: f64 = progress_slots
                                    .iter()
                                    .map(|s| s.load(Ordering::Relaxed) as f64)
                                    .sum::<f64>()
                                    / progress_slots.len() as f64;
                                let overall_pct = 15.0 + (avg * 60.0 / 100.0);
                                let step = format!("transcoding {} {:.0}%", quality_name, pct);
                                store::update_status(
                                    store,
                                    job_id,
                                    JobStatus::Processing,
                                    &step,
                                    overall_pct,
                                )
                                .await;

                                info!(
                                    quality = %quality_name,
                                    progress = format!("{:.0}%", pct),
                                    overall = format!("{:.0}%", overall_pct),
                                    "transcoding progress"
                                );
                                last_logged_decile = decile;
                            }
                        }
                    }
                }
            }
        }
    };

    let (output, ()) = tokio::join!(child.wait_with_output(), read_progress);
    let output =
        output.map_err(|e| EncodingError::Transcode(format!("ffmpeg process error: {}", e)))?;

    if !output.status.success() {
        return Err(EncodingError::Transcode(format!(
            "{} transcode failed (exit {}): {}",
            quality_name,
            output.status,
            stderr_tail(&output.stderr, 1000)
        )));
    }

    // Count .ts segment files
    let segment_count = count_segments(&output_dir).await?;

    if segment_count == 0 {
        return Err(EncodingError::Transcode(format!(
            "{} transcode produced no segments",
            quality_name
        )));
    }

    info!(
        quality = %quality_name,
        segment_count,
        "transcode completed"
    );

    Ok(TranscodeResult {
        quality: profile.quality,
        output_dir,
        playlist_path,
        segment_count,
    })
}

async fn count_segments(dir: &Path) -> Result<u32> {
    let mut count = 0u32;
    let mut entries = tokio::fs::read_dir(dir).await?;
    while let Some(entry) = entries.next_entry().await? {
        if entry
            .file_name()
            .to_string_lossy()
            .ends_with(".ts")
        {
            count += 1;
        }
    }
    Ok(count)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::config::test_config;
    use crate::domain::profile::Quality;
    use crate::pipeline::tests::write_script;
    use std::process::Command;
    use uuid::Uuid;

    /// A transcoder whose ffmpeg is a shell script. The script runs in the
    /// temp dir and finds the path of its playlist in $playlist.
    fn transcoder(script: &str) -> Transcoder {
        let temp_dir = std::env::temp_dir().join(format!("transcoder-test-{}", Uuid::new_v4()));
        std::fs::create_dir_all(&temp_dir).unwrap();
        let ffmpeg = temp_dir.join("ffmpeg");
        write_script(
            &ffmpeg,
            &format!(
                "for playlist; do :; done\ncd {}\n{script}",
                temp_dir.display()
            ),
        );

        let mut config = test_config().encoding;
        config.temp_dir = temp_dir.to_string_lossy().into_owned();
        config.ffmpeg_path = ffmpeg.to_string_lossy().into_owned();
        Transcoder::new(&config)
    }

    fn metadata(target_qualities: &[Quality]) -> VideoMetadata {
        VideoMetadata {
            codec: "h264".into(),
            width: 3840,
            height: 2160,
            duration_secs: 10.0,
            file_size_bytes: 1,
            target_qualities: target_qualities.to_vec(),
        }
    }

    #[tokio::test]
    async fn transcode_all_respects_global_ffmpeg_limit() {
        // Every run writes down how many run at that moment.
        let transcoder = transcoder(
            "touch running.$$\n\
             ls running.* | wc -l >> counts\n\
             sleep 0.1\n\
             rm running.$$\n\
             touch \"${playlist%/*}/segment_000.ts\"",
        );
        let store = store::unread_store().await;
        let metadata = metadata(Quality::all());
        let source = Path::new("source.mp4");

        let (first, second) = tokio::join!(
            transcoder.transcode_all(source, "job-1", &metadata, &store),
            transcoder.transcode_all(source, "job-2", &metadata, &store),
        );

        for results in [first.unwrap(), second.unwrap()] {
            let qualities: Vec<_> = results.iter().map(|r| r.quality).collect();
            assert_eq!(qualities, Quality::all());
        }
        let counts = std::fs::read_to_string(transcoder.temp_dir.join("counts")).unwrap();
        let counts: Vec<usize> = counts.lines().map(|n| n.trim().parse().unwrap()).collect();
        assert_eq!(counts.len(), 8);
        assert_eq!(counts.into_iter().max(), Some(2));
        std::fs::remove_dir_all(&transcoder.temp_dir).unwrap();
    }

    fn is_running(pid: &str) -> bool {
        Command::new("sh")
            .args(["-c", r#"kill -0 "$0" 2>/dev/null"#, pid])
            .status()
            .unwrap()
            .success()
    }

    async fn wait_until(what: &str, condition: impl Fn() -> bool) {
        tokio::time::timeout(Duration::from_secs(5), async {
            while !condition() {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await
        .unwrap_or_else(|_| panic!("{what}"));
    }

    #[tokio::test]
    async fn transcode_all_when_dropped_kills_ffmpeg() {
        let transcoder = transcoder("echo $$ > pid.new\nmv pid.new pid\nexec sleep 60");
        let pid_file = transcoder.temp_dir.join("pid");
        let store = store::unread_store().await;
        let metadata = metadata(&[Quality::Q360p]);

        tokio::select! {
            _ = transcoder.transcode_all(Path::new("source.mp4"), "job-1", &metadata, &store) => {
                panic!("ffmpeg should still run");
            }
            _ = wait_until("ffmpeg should start", || pid_file.exists()) => {}
        }

        let pid = std::fs::read_to_string(&pid_file).unwrap();
        wait_until("ffmpeg should be killed", || !is_running(pid.trim())).await;
        std::fs::remove_dir_all(&transcoder.temp_dir).unwrap();
    }

    #[tokio::test]
    async fn transcode_all_when_ffmpeg_hangs_returns_error() {
        let mut transcoder = transcoder("exec sleep 60");
        transcoder.ffmpeg_timeout = Duration::from_millis(50);
        let store = store::unread_store().await;
        let metadata = metadata(&[Quality::Q360p]);

        let error = transcoder
            .transcode_all(Path::new("source.mp4"), "job-1", &metadata, &store)
            .await
            .unwrap_err();

        assert!(
            matches!(error, EncodingError::TranscodeTimeout(_)),
            "{error}"
        );
        std::fs::remove_dir_all(&transcoder.temp_dir).unwrap();
    }
}
