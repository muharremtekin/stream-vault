use std::collections::{HashMap, HashSet};
use std::sync::Arc;

use chrono::{DateTime, Utc};
use tokio::sync::Mutex;
use tracing::info;

use crate::domain::profile::{EncodingProfile, Quality};
use crate::error::Result;
use crate::messaging::models::{EncodingJob, EncodingOutput};
use crate::storage::StorageClient;

use super::{ThumbnailResult, TranscodeResult};

pub struct Uploader {
    storage: Arc<dyn StorageClient>,
    encoded_bucket: String,
    thumbnails_bucket: String,
    /// For each content the creation time of the job whose video is online. Locked
    /// during an upload: two jobs of the same content would delete each other's files.
    /// Need not survive a restart: an unfinished older job then starts again and
    /// downloads the newest file, because every upload replaces the source file.
    /// If that file is broken, the older video does not come online either.
    online: Mutex<HashMap<String, DateTime<Utc>>>,
}

impl Uploader {
    pub fn new(
        storage: Arc<dyn StorageClient>,
        encoded_bucket: String,
        thumbnails_bucket: String,
    ) -> Self {
        Self {
            storage,
            encoded_bucket,
            thumbnails_bucket,
            online: Mutex::default(),
        }
    }

    /// Upload all transcoded segments, playlists, and thumbnails to MinIO, then
    /// delete what an earlier video of the same content left behind.
    /// Returns the list of EncodingOutput for the result message, or None without
    /// touching a file when a newer video of the content is already online.
    #[tracing::instrument(skip_all, fields(content_id = %job.content_id))]
    pub async fn upload_all(
        &self,
        job: &EncodingJob,
        transcode_results: &[TranscodeResult],
        thumbnail_result: &ThumbnailResult,
    ) -> Result<Option<Vec<EncodingOutput>>> {
        let content_id = &job.content_id;
        let mut online = self.online.lock().await;
        if online.get(content_id).is_some_and(|newest| *newest > job.created_at) {
            return Ok(None);
        }

        let mut outputs = Vec::new();
        let mut uploaded_keys = HashSet::new();

        // Upload each quality's segments + playlist
        for result in transcode_results {
            let profile = EncodingProfile::for_quality(result.quality);
            let quality_str = result.quality.as_str();
            let base_key = format!("{}/{}", content_id, quality_str);

            // Upload playlist
            let playlist_key = format!("{}/playlist.m3u8", base_key);
            self.storage
                .upload_from_file(
                    &self.encoded_bucket,
                    &playlist_key,
                    &result.playlist_path,
                    "application/vnd.apple.mpegurl",
                )
                .await?;
            uploaded_keys.insert(playlist_key.clone());

            // Upload segments and accumulate total file size
            let mut total_bytes: i64 = 0;

            // Include playlist size
            if let Ok(meta) = tokio::fs::metadata(&result.playlist_path).await {
                total_bytes += meta.len() as i64;
            }

            let mut entries = tokio::fs::read_dir(&result.output_dir).await?;
            while let Some(entry) = entries.next_entry().await? {
                let file_name = entry.file_name();
                let file_name_str = file_name.to_string_lossy();

                if file_name_str.ends_with(".ts") {
                    if let Ok(meta) = entry.metadata().await {
                        total_bytes += meta.len() as i64;
                    }
                    let segment_key = format!("{}/{}", base_key, file_name_str);
                    self.storage
                        .upload_from_file(
                            &self.encoded_bucket,
                            &segment_key,
                            &entry.path(),
                            "video/mp2t",
                        )
                        .await?;
                    uploaded_keys.insert(segment_key);
                }
            }

            info!(
                quality = quality_str,
                segments = result.segment_count,
                file_size_bytes = total_bytes,
                "uploaded quality"
            );

            outputs.push(EncodingOutput {
                quality: quality_str.to_string(),
                width: profile.width,
                height: profile.height,
                bitrate_kbps: profile.video_bitrate_kbps,
                file_size_bytes: total_bytes,
                segment_count: result.segment_count as i32,
                playlist_path: playlist_key,
            });
        }

        // Upload thumbnails
        self.upload_thumbnails(content_id, thumbnail_result).await?;

        self.delete_old_files(content_id, &uploaded_keys).await?;

        online.insert(content_id.clone(), job.created_at);
        Ok(Some(outputs))
    }

    /// Delete the encoded files of the content that this upload did not write.
    /// The manifest offers every quality directory it finds, so the qualities of
    /// an earlier video would be played together with the new one.
    async fn delete_old_files(
        &self,
        content_id: &str,
        uploaded_keys: &HashSet<String>,
    ) -> Result<()> {
        let mut deleted = 0;
        for quality in Quality::all() {
            let prefix = format!("{}/{}/", content_id, quality.as_str());
            for key in self.storage.list(&self.encoded_bucket, &prefix).await? {
                if !uploaded_keys.contains(&key) {
                    self.storage.delete(&self.encoded_bucket, &key).await?;
                    deleted += 1;
                }
            }
        }

        if deleted > 0 {
            info!(deleted, "deleted files of an earlier video");
        }
        Ok(())
    }

    async fn upload_thumbnails(
        &self,
        content_id: &str,
        thumbnail_result: &ThumbnailResult,
    ) -> Result<()> {
        let base_key = content_id;

        // Upload poster
        let poster_key = format!("{}/poster.jpg", base_key);
        self.storage
            .upload_from_file(
                &self.thumbnails_bucket,
                &poster_key,
                &thumbnail_result.poster_path,
                "image/jpeg",
            )
            .await?;

        // Upload thumbnails
        for thumb in &thumbnail_result.thumbnails {
            let thumb_key = format!("{}/{}", base_key, thumb.name);
            self.storage
                .upload_from_file(
                    &self.thumbnails_bucket,
                    &thumb_key,
                    &thumb.path,
                    "image/jpeg",
                )
                .await?;
        }

        info!(
            count = thumbnail_result.thumbnails.len() + 1,
            "uploaded thumbnails"
        );

        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use async_trait::async_trait;
    use bytes::Bytes;
    use std::collections::BTreeSet;
    use std::path::{Path, PathBuf};

    /// Remembers the keys of the encoded bucket.
    struct KeyStorage(std::sync::Mutex<BTreeSet<String>>);

    impl KeyStorage {
        fn new(keys: &[&str]) -> Arc<Self> {
            let keys = keys.iter().map(|k| k.to_string()).collect();
            Arc::new(Self(std::sync::Mutex::new(keys)))
        }

        fn keys(&self) -> Vec<String> {
            self.0.lock().unwrap().iter().cloned().collect()
        }
    }

    #[async_trait]
    impl StorageClient for KeyStorage {
        async fn download_to_file(&self, _: &str, _: &str, _: &Path) -> Result<u64> {
            unimplemented!()
        }
        async fn upload_from_file(&self, bucket: &str, key: &str, _: &Path, _: &str) -> Result<()> {
            // Lets another upload run in between
            tokio::task::yield_now().await;
            if bucket == "encoded" {
                self.0.lock().unwrap().insert(key.into());
            }
            Ok(())
        }
        async fn upload_bytes(&self, _: &str, _: &str, _: Bytes, _: &str) -> Result<()> {
            unimplemented!()
        }
        async fn list(&self, bucket: &str, prefix: &str) -> Result<Vec<String>> {
            assert_eq!(bucket, "encoded");
            let keys = self.0.lock().unwrap();
            Ok(keys.iter().filter(|k| k.starts_with(prefix)).cloned().collect())
        }
        async fn delete(&self, bucket: &str, key: &str) -> Result<()> {
            assert_eq!(bucket, "encoded");
            assert!(self.0.lock().unwrap().remove(key));
            Ok(())
        }
        async fn exists(&self, _: &str, _: &str) -> Result<bool> {
            unimplemented!()
        }
        async fn health_check(&self, _: &str) -> Result<()> {
            unimplemented!()
        }
    }

    /// A job of movie-1, the higher number is the later one.
    fn job(number: i64) -> EncodingJob {
        EncodingJob {
            job_id: format!("job-{number}"),
            content_id: "movie-1".into(),
            source_path: "movie-1/original.mp4".into(),
            source_bucket: "raw".into(),
            requested_by: "admin".into(),
            created_at: DateTime::from_timestamp(number, 0).unwrap(),
        }
    }

    /// Uploads a video with one segment in each of the given qualities.
    /// Returns the number of uploaded qualities.
    async fn upload(uploader: &Uploader, job: EncodingJob, qualities: &[Quality]) -> Option<usize> {
        let dir = test_dir();
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(dir.join("playlist.m3u8"), "playlist").unwrap();
        std::fs::write(dir.join("segment_000.ts"), "segment").unwrap();
        let results: Vec<_> = qualities
            .iter()
            .map(|quality| TranscodeResult {
                quality: *quality,
                playlist_path: dir.join("playlist.m3u8"),
                output_dir: dir.clone(),
                segment_count: 1,
            })
            .collect();
        let thumbnails = ThumbnailResult {
            poster_path: dir.join("poster.jpg"),
            thumbnails: vec![],
        };

        let outputs = uploader
            .upload_all(&job, &results, &thumbnails)
            .await
            .unwrap();

        std::fs::remove_dir_all(&dir).unwrap();
        outputs.map(|outputs| outputs.len())
    }

    fn test_dir() -> PathBuf {
        std::env::temp_dir().join(format!("uploader-test-{}", uuid::Uuid::new_v4()))
    }

    #[tokio::test]
    async fn upload_all_deletes_files_of_an_earlier_video() {
        let storage = KeyStorage::new(&[
            "movie-1/360p/playlist.m3u8",
            "movie-1/360p/segment_000.ts",
            "movie-1/360p/segment_001.ts",
            "movie-1/1080p/playlist.m3u8",
            "movie-1/1080p/segment_000.ts",
            // Another content whose id starts the same
            "movie-1_s1_e1/1080p/playlist.m3u8",
        ]);
        let uploader = Uploader::new(storage.clone(), "encoded".into(), "thumbnails".into());

        assert_eq!(upload(&uploader, job(1), &[Quality::Q360p]).await, Some(1));

        assert_eq!(
            storage.keys(),
            [
                "movie-1/360p/playlist.m3u8",
                "movie-1/360p/segment_000.ts",
                "movie-1_s1_e1/1080p/playlist.m3u8",
            ]
        );
    }

    #[tokio::test]
    async fn upload_all_of_two_videos_at_once_keeps_one_complete_video() {
        let storage = KeyStorage::new(&[]);
        let uploader = Uploader::new(storage.clone(), "encoded".into(), "thumbnails".into());

        tokio::join!(
            upload(&uploader, job(1), &[Quality::Q360p, Quality::Q720p]),
            upload(&uploader, job(2), &[Quality::Q360p]),
        );

        assert_eq!(
            storage.keys(),
            ["movie-1/360p/playlist.m3u8", "movie-1/360p/segment_000.ts"]
        );
    }

    #[tokio::test]
    async fn upload_all_of_an_older_video_keeps_the_newer_one() {
        let storage = KeyStorage::new(&[]);
        let uploader = Uploader::new(storage.clone(), "encoded".into(), "thumbnails".into());
        let newer_video = ["movie-1/360p/playlist.m3u8", "movie-1/360p/segment_000.ts"];

        assert_eq!(upload(&uploader, job(2), &[Quality::Q360p]).await, Some(1));
        assert_eq!(upload(&uploader, job(1), &[Quality::Q720p]).await, None);
        assert_eq!(storage.keys(), newer_video);

        // The same job again, its message was delivered twice
        assert_eq!(upload(&uploader, job(2), &[Quality::Q360p]).await, Some(1));

        let mut other_content = job(1);
        other_content.content_id = "movie-2".into();
        assert_eq!(upload(&uploader, other_content, &[Quality::Q360p]).await, Some(1));
    }

    #[tokio::test]
    async fn upload_all_of_an_older_video_succeeds_when_the_newer_one_failed() {
        let storage = KeyStorage::new(&[]);
        let uploader = Uploader::new(storage.clone(), "encoded".into(), "thumbnails".into());
        let missing = TranscodeResult {
            quality: Quality::Q360p,
            playlist_path: test_dir(),
            output_dir: test_dir(),
            segment_count: 1,
        };
        let thumbnails = ThumbnailResult {
            poster_path: test_dir(),
            thumbnails: vec![],
        };

        let newer = uploader.upload_all(&job(2), &[missing], &thumbnails).await;

        assert!(newer.is_err());
        assert_eq!(upload(&uploader, job(1), &[Quality::Q360p]).await, Some(1));
    }
}
