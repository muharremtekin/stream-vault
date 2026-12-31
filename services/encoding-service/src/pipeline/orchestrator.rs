use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Instant;

use async_trait::async_trait;
use tracing::{error, info, warn};
use uuid::Uuid;

use crate::config::{EncodingConfig, MinIOConfig};
use crate::domain::job::{Job, JobOutput};
use crate::domain::status::JobStatus;
use crate::error::{EncodingError, Result};
use crate::messaging::consumer::JobProcessor;
use crate::messaging::models::{EncodingJob, EncodingOutput, EncodingResult};
use crate::messaging::publisher::ResultPublisher;
use crate::metrics;
use crate::storage::StorageClient;
use crate::store::{self, JobStore};

use super::thumbnail::ThumbnailGenerator;
use super::transcoder::Transcoder;
use super::uploader::Uploader;
use super::validator::Validator;

pub struct PipelineOrchestrator {
    validator: Validator,
    transcoder: Transcoder,
    thumbnail_gen: ThumbnailGenerator,
    uploader: Uploader,
    publisher: Arc<dyn ResultPublisher>,
    storage: Arc<dyn StorageClient>,
    raw_bucket: String,
    temp_dir: PathBuf,
    store: JobStore,
}

impl PipelineOrchestrator {
    pub fn new(
        encoding_config: &EncodingConfig,
        minio_config: &MinIOConfig,
        storage: Arc<dyn StorageClient>,
        publisher: Arc<dyn ResultPublisher>,
        store: JobStore,
    ) -> Self {
        let temp_dir = PathBuf::from(&encoding_config.temp_dir);
        Self {
            validator: Validator::new(encoding_config.ffprobe_path.clone()),
            transcoder: Transcoder::new(encoding_config),
            thumbnail_gen: ThumbnailGenerator::new(encoding_config.ffmpeg_path.clone()),
            uploader: Uploader::new(
                Arc::clone(&storage),
                minio_config.encoded_bucket.clone(),
                minio_config.thumbnails_bucket.clone(),
            ),
            publisher,
            storage,
            raw_bucket: minio_config.raw_bucket.clone(),
            temp_dir,
            store,
        }
    }

    /// Returns the uploaded outputs and the length of the video in seconds, or None
    /// when a newer video of the content is already online.
    #[tracing::instrument(skip_all, fields(job_id = %job.job_id))]
    async fn run_pipeline(
        &self,
        job: &EncodingJob,
        job_dir: &Path,
    ) -> Result<Option<(Vec<EncodingOutput>, f64)>> {
        // Step 0: Create job temp directory
        tokio::fs::create_dir_all(job_dir).await?;

        // Step 1: Download source file from MinIO (0% → 5%)
        store::update_status(&self.store, &job.job_id, JobStatus::Processing, "downloading", 5.0).await;
        let source_path = job_dir.join("source.mp4");
        info!(job_id = %job.job_id, step = "download", "downloading source file");
        let bytes = self
            .storage
            .download_to_file(&self.raw_bucket, &job.source_path, &source_path)
            .await?;
        info!(job_id = %job.job_id, bytes, "source file downloaded");

        // Step 2: Validate (5% → 10%)
        store::update_status(&self.store, &job.job_id, JobStatus::Processing, "validating", 10.0).await;
        info!(job_id = %job.job_id, step = "validate", "validating source file");
        let metadata = self.validator.validate(&source_path).await?;

        // Step 3: Transcode + Segment (15% → 75%, per-quality progress updated by transcoder)
        store::update_status(&self.store, &job.job_id, JobStatus::Processing, "transcoding", 15.0).await;
        info!(job_id = %job.job_id, step = "transcode", qualities = metadata.target_qualities.len(), "starting transcode");
        let transcode_results = self
            .transcoder
            .transcode_all(&source_path, &job.job_id, &metadata, &self.store)
            .await?;
        info!(job_id = %job.job_id, "transcode completed");

        // Step 4: Generate thumbnails (75% → 80%)
        store::update_status(&self.store, &job.job_id, JobStatus::Processing, "thumbnailing", 80.0).await;
        info!(job_id = %job.job_id, step = "thumbnail", "generating thumbnails");
        let thumb_dir = job_dir.join("thumbnails");
        let thumbnail_result = self
            .thumbnail_gen
            .generate(&source_path, metadata.duration_secs, &thumb_dir)
            .await?;

        // Step 5: Upload everything to MinIO (80% → 90%)
        store::update_status(&self.store, &job.job_id, JobStatus::Processing, "uploading", 90.0).await;
        info!(job_id = %job.job_id, step = "upload", "uploading to storage");
        let Some(outputs) = self
            .uploader
            .upload_all(job, &transcode_results, &thumbnail_result)
            .await?
        else {
            return Ok(None);
        };
        info!(job_id = %job.job_id, output_count = outputs.len(), "upload completed");

        Ok(Some((outputs, metadata.duration_secs)))
    }
}

/// The gauge count and the temp directory of a running job. Released on every
/// exit, also when the consumer drops the job halfway.
struct ActiveJob {
    dir: PathBuf,
}

impl ActiveJob {
    fn new(dir: PathBuf) -> Self {
        metrics::ENCODING_ACTIVE_JOBS.inc();
        Self { dir }
    }
}

impl Drop for ActiveJob {
    fn drop(&mut self) {
        metrics::ENCODING_ACTIVE_JOBS.dec();
        if let Err(e) = std::fs::remove_dir_all(&self.dir) {
            warn!(path = ?self.dir, error = %e, "failed to clean up temp directory");
        } else {
            info!(path = ?self.dir, "cleaned up temp directory");
        }
    }
}

/// Deletes the job directories that a killed process could not clean up.
pub async fn delete_leftover_job_dirs(temp_dir: impl AsRef<Path>) -> Result<()> {
    let mut entries = tokio::fs::read_dir(temp_dir).await?;
    while let Some(entry) = entries.next_entry().await? {
        // Job IDs are UUIDs. Everything else is not ours, temp_dir may be shared.
        if Uuid::parse_str(&entry.file_name().to_string_lossy()).is_ok() {
            tokio::fs::remove_dir_all(entry.path()).await?;
            info!(path = ?entry.path(), "deleted leftover job directory");
        }
    }
    Ok(())
}

#[async_trait]
impl JobProcessor for PipelineOrchestrator {
    async fn mark_queued(&self, job: &EncodingJob) {
        store::insert_job(&self.store, Job::queued(job)).await;
    }

    #[tracing::instrument(skip_all, fields(job_id = %job.job_id, content_id = %job.content_id))]
    async fn process(&self, job: EncodingJob) -> Result<()> {
        let start = Instant::now();
        let active_job = ActiveJob::new(self.temp_dir.join(&job.job_id));

        // Insert job into store
        let domain_job = Job::from_encoding_job(&job);
        store::insert_job(&self.store, domain_job).await;

        info!(
            job_id = %job.job_id,
            content_id = %job.content_id,
            source = %job.source_path,
            "starting encoding pipeline"
        );

        let result = self.run_pipeline(&job, &active_job.dir).await;

        match result {
            Ok(Some((outputs, video_secs))) => {
                let elapsed = start.elapsed();
                metrics::ENCODING_JOBS_TOTAL.with_label_values(&["completed"]).inc();
                metrics::ENCODING_JOB_DURATION_SECONDS.with_label_values(&["all"]).observe(elapsed.as_secs_f64());
                info!(
                    job_id = %job.job_id,
                    content_id = %job.content_id,
                    qualities = outputs.len(),
                    elapsed_secs = elapsed.as_secs_f64(),
                    "encoding pipeline completed"
                );

                // Update store with completed status
                let domain_outputs: Vec<JobOutput> = outputs.iter().map(JobOutput::from).collect();
                store::complete_job(&self.store, &job.job_id, domain_outputs).await;

                let encoding_result = EncodingResult {
                    event_id: Uuid::new_v4().to_string(),
                    event_type: "encoding.job.completed".into(),
                    timestamp: chrono::Utc::now().to_rfc3339(),
                    source: "encoding-service".into(),
                    correlation_id: job.job_id.clone(),
                    job_id: job.job_id.clone(),
                    content_id: job.content_id.clone(),
                    status: "completed".into(),
                    outputs,
                    duration_seconds: video_secs.round() as i64,
                    error_message: None,
                    completed_at: chrono::Utc::now().to_rfc3339(),
                    requested_by: job.requested_by.clone(),
                };

                self.publisher
                    .publish_completed(encoding_result)
                    .await
                    .map_err(|e| EncodingError::Publish(e.to_string()))
            }
            Ok(None) => {
                metrics::ENCODING_JOBS_TOTAL.with_label_values(&["cancelled"]).inc();
                info!(
                    job_id = %job.job_id,
                    content_id = %job.content_id,
                    "job cancelled, a newer video of the content is online"
                );
                // No result event: it would replace the data of the newer video
                store::cancel_job(&self.store, &job.job_id, "replaced by a newer upload").await;
                Ok(())
            }
            Err(e) => {
                let elapsed = start.elapsed();
                metrics::ENCODING_JOB_DURATION_SECONDS.with_label_values(&["all"]).observe(elapsed.as_secs_f64());
                error!(
                    job_id = %job.job_id,
                    content_id = %job.content_id,
                    error = %e,
                    elapsed_secs = elapsed.as_secs_f64(),
                    "encoding pipeline failed"
                );

                // Return error so consumer can retry
                Err(e)
            }
        }
    }

    async fn on_failed(&self, job: &EncodingJob, error: &EncodingError) {
        metrics::ENCODING_JOBS_TOTAL
            .with_label_values(&["failed"])
            .inc();

        // Update store with failed status
        store::fail_job(&self.store, &job.job_id, &error.to_string()).await;

        let encoding_result = EncodingResult {
            event_id: Uuid::new_v4().to_string(),
            event_type: "encoding.job.failed".into(),
            timestamp: chrono::Utc::now().to_rfc3339(),
            source: "encoding-service".into(),
            correlation_id: job.job_id.clone(),
            job_id: job.job_id.clone(),
            content_id: job.content_id.clone(),
            status: "failed".into(),
            outputs: vec![],
            duration_seconds: 0,
            error_message: Some(error.to_string()),
            completed_at: chrono::Utc::now().to_rfc3339(),
            requested_by: job.requested_by.clone(),
        };

        // Best-effort publish failure result
        if let Err(pub_err) = self.publisher.publish_failed(encoding_result).await {
            error!(job_id = %job.job_id, error = %pub_err, "failed to publish failure result");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::config::{EncodingConfig, MinIOConfig};
    use crate::messaging::consumer::JobProcessor;
    use crate::messaging::models::{EncodingJob, EncodingResult};
    use crate::messaging::publisher::ResultPublisher;
    use crate::pipeline::tests::write_script;
    use crate::storage::StorageClient;
    use crate::store;
    use bytes::Bytes;
    use std::path::Path;
    use std::sync::Mutex;

    /// A storage client, named after what its download_to_file does.
    enum StubStorageClient {
        Fails,
        Hangs,
        Works,
    }

    #[async_trait]
    impl StorageClient for StubStorageClient {
        async fn download_to_file(&self, _: &str, _: &str, dest: &Path) -> Result<u64> {
            match self {
                Self::Fails => Err(EncodingError::Storage("simulated download failure".into())),
                Self::Hangs => std::future::pending().await,
                Self::Works => {
                    tokio::fs::write(dest, "video").await?;
                    Ok(5)
                }
            }
        }
        async fn upload_from_file(&self, _: &str, _: &str, _: &Path, _: &str) -> Result<()> {
            Ok(())
        }
        async fn upload_bytes(&self, _: &str, _: &str, _: Bytes, _: &str) -> Result<()> {
            Ok(())
        }
        async fn list(&self, _: &str, _: &str) -> Result<Vec<String>> {
            Ok(vec![])
        }
        async fn delete(&self, _: &str, _: &str) -> Result<()> {
            Ok(())
        }
        async fn exists(&self, _: &str, _: &str) -> Result<bool> {
            Ok(false)
        }
        async fn health_check(&self, _: &str) -> Result<()> {
            Ok(())
        }
    }

    /// A publisher mock that records calls.
    struct MockPublisher {
        completed_calls: Mutex<Vec<EncodingResult>>,
        failed_calls: Mutex<Vec<EncodingResult>>,
    }

    impl MockPublisher {
        fn new() -> Self {
            Self {
                completed_calls: Mutex::new(Vec::new()),
                failed_calls: Mutex::new(Vec::new()),
            }
        }
    }

    #[async_trait]
    impl ResultPublisher for MockPublisher {
        async fn publish_completed(&self, result: EncodingResult) -> Result<()> {
            self.completed_calls.lock().unwrap().push(result);
            Ok(())
        }
        async fn publish_failed(&self, result: EncodingResult) -> Result<()> {
            self.failed_calls.lock().unwrap().push(result);
            Ok(())
        }
    }

    fn test_encoding_config() -> EncodingConfig {
        EncodingConfig {
            temp_dir: std::env::temp_dir()
                .join(format!("encoding-test-{}", Uuid::new_v4()))
                .to_string_lossy()
                .into_owned(),
            ffmpeg_path: "ffmpeg".into(),
            ffprobe_path: "ffprobe".into(),
            max_concurrent_jobs: 1,
            max_concurrent_ffmpeg: 1,
            ffmpeg_timeout_secs: 60,
        }
    }

    fn test_minio_config() -> MinIOConfig {
        MinIOConfig {
            endpoint: "localhost:9000".into(),
            access_key: "test".into(),
            secret_key: "test".into(),
            use_ssl: false,
            raw_bucket: "streamvault-raw".into(),
            encoded_bucket: "streamvault-encoded".into(),
            thumbnails_bucket: "streamvault-thumbnails".into(),
            region: "us-east-1".into(),
        }
    }

    fn test_encoding_job() -> EncodingJob {
        EncodingJob {
            job_id: "test-job-001".into(),
            content_id: "movie-123".into(),
            source_path: "movie-123/original.mp4".into(),
            source_bucket: "streamvault-raw".into(),
            requested_by: "admin-user".into(),
            created_at: chrono::Utc::now(),
        }
    }

    async fn test_store() -> store::JobStore {
        store::JobStore::new("redis://localhost:6379/15")
            .await
            .expect("redis required for integration tests (DB 15)")
    }

    #[tokio::test]
    #[ignore]
    async fn process_inserts_job_into_store() {
        let store = test_store().await;
        let publisher: Arc<dyn ResultPublisher> = Arc::new(MockPublisher::new());
        let storage: Arc<dyn StorageClient> = Arc::new(StubStorageClient::Fails);

        let orchestrator = PipelineOrchestrator::new(
            &test_encoding_config(),
            &test_minio_config(),
            storage,
            publisher,
            store.clone(),
        );

        // Its own id: another test checks the status of the default job in the same Redis
        let mut job = test_encoding_job();
        job.job_id = "test-job-insert".into();
        let _ = orchestrator.process(job).await;

        // Job should exist in store regardless of pipeline outcome
        let stored_job = store.get_job("test-job-insert").await;
        assert!(stored_job.is_some(), "job should be inserted into store");
        assert_eq!(stored_job.unwrap().content_id, "movie-123");
    }

    #[tokio::test]
    async fn process_with_failing_download_publishes_failure() {
        let mock_pub = Arc::new(MockPublisher::new());
        let publisher: Arc<dyn ResultPublisher> = Arc::clone(&mock_pub) as Arc<dyn ResultPublisher>;
        let storage: Arc<dyn StorageClient> = Arc::new(StubStorageClient::Fails);

        let orchestrator = PipelineOrchestrator::new(
            &test_encoding_config(),
            &test_minio_config(),
            storage,
            publisher,
            store::unread_store().await,
        );

        let job = test_encoding_job();
        let error = orchestrator
            .process(job.clone())
            .await
            .expect_err("process should fail when download fails");

        // The next attempt may still succeed
        assert!(mock_pub.failed_calls.lock().unwrap().is_empty());

        orchestrator.on_failed(&job, &error).await;

        // Publisher should have received a failure event
        let failed = mock_pub.failed_calls.lock().unwrap();
        assert_eq!(failed.len(), 1, "should publish exactly one failure");
        assert_eq!(failed[0].status, "failed");
        assert_eq!(failed[0].job_id, "test-job-001");
        assert_eq!(failed[0].content_id, "movie-123");
        assert!(
            failed[0].error_message.is_some(),
            "failure should include error message"
        );
        assert_eq!(failed[0].event_type, "encoding.job.failed");
        assert_eq!(failed[0].requested_by, "admin-user");

        // No completed events should be published
        let completed = mock_pub.completed_calls.lock().unwrap();
        assert_eq!(completed.len(), 0, "should not publish completed event");
    }

    #[tokio::test]
    #[ignore]
    async fn process_with_failing_download_marks_job_as_failed_in_store() {
        let store = test_store().await;
        let publisher: Arc<dyn ResultPublisher> = Arc::new(MockPublisher::new());
        let storage: Arc<dyn StorageClient> = Arc::new(StubStorageClient::Fails);

        let orchestrator = PipelineOrchestrator::new(
            &test_encoding_config(),
            &test_minio_config(),
            storage,
            publisher,
            store.clone(),
        );

        let job = test_encoding_job();
        let error = orchestrator.process(job.clone()).await.unwrap_err();
        orchestrator.on_failed(&job, &error).await;

        // Job in store should be marked as Failed
        let stored_job = store.get_job("test-job-001").await.unwrap();
        assert_eq!(
            stored_job.status,
            crate::domain::status::JobStatus::Failed,
            "job should be marked as Failed"
        );
        assert!(
            stored_job.error_message.is_some(),
            "failed job should have error message"
        );
    }

    /// A publisher that cannot reach the broker.
    struct BrokenPublisher;

    #[async_trait]
    impl ResultPublisher for BrokenPublisher {
        async fn publish_completed(&self, _: EncodingResult) -> Result<()> {
            Err(EncodingError::Internal("broker is away".into()))
        }
        async fn publish_failed(&self, _: EncodingResult) -> Result<()> {
            Err(EncodingError::Internal("broker is away".into()))
        }
    }

    /// Scripts stand in for ffmpeg and ffprobe: every video is 360p and 95.6 seconds long.
    fn test_config_with_scripts() -> EncodingConfig {
        let mut config = test_encoding_config();
        let temp_dir = PathBuf::from(&config.temp_dir);
        std::fs::create_dir_all(&temp_dir).unwrap();

        let ffprobe = temp_dir.join("ffprobe");
        write_script(
            &ffprobe,
            r#"echo '{"streams":[{"codec_type":"video","width":640,"height":360,"duration":"95.6"}]}'"#,
        );
        config.ffprobe_path = ffprobe.to_string_lossy().into_owned();
        let ffmpeg = temp_dir.join("ffmpeg");
        write_script(
            &ffmpeg,
            r#"for output; do :; done; touch "$output" "${output%/*}/segment_000.ts""#,
        );
        config.ffmpeg_path = ffmpeg.to_string_lossy().into_owned();
        config
    }

    #[tokio::test]
    async fn process_publishes_the_length_of_the_video() {
        let config = test_config_with_scripts();
        let publisher = Arc::new(MockPublisher::new());
        let orchestrator = PipelineOrchestrator::new(
            &config,
            &test_minio_config(),
            Arc::new(StubStorageClient::Works),
            publisher.clone(),
            store::unread_store().await,
        );

        orchestrator.process(test_encoding_job()).await.unwrap();

        let completed = publisher.completed_calls.lock().unwrap();
        assert_eq!(completed.len(), 1);
        assert_eq!(completed[0].duration_seconds, 96);
        std::fs::remove_dir_all(&config.temp_dir).unwrap();
    }

    #[tokio::test]
    #[ignore]
    async fn process_of_an_older_job_is_cancelled_when_the_newer_video_is_online() {
        let config = test_config_with_scripts();
        let store = test_store().await;
        let publisher = Arc::new(MockPublisher::new());
        let orchestrator = PipelineOrchestrator::new(
            &config,
            &test_minio_config(),
            Arc::new(StubStorageClient::Works),
            publisher.clone(),
            store.clone(),
        );
        let mut older = test_encoding_job();
        older.job_id = "test-job-older".into();
        let mut newer = test_encoding_job();
        newer.job_id = "test-job-newer".into();
        newer.created_at = older.created_at + chrono::Duration::seconds(1);

        orchestrator.process(newer).await.unwrap();
        orchestrator.process(older).await.unwrap();

        // A result of the older job would replace the data of the newer video
        let completed = publisher.completed_calls.lock().unwrap();
        assert_eq!(completed.len(), 1);
        assert_eq!(completed[0].job_id, "test-job-newer");
        assert!(publisher.failed_calls.lock().unwrap().is_empty());
        let job = store.get_job("test-job-older").await.unwrap();
        assert_eq!(job.status, JobStatus::Cancelled);
        assert_eq!(job.current_step, "replaced by a newer upload");
        std::fs::remove_dir_all(&config.temp_dir).unwrap();
    }

    #[tokio::test]
    async fn process_when_publish_fails_returns_publish_error_and_deletes_job_dir() {
        let config = test_config_with_scripts();
        let temp_dir = PathBuf::from(&config.temp_dir);
        let orchestrator = PipelineOrchestrator::new(
            &config,
            &test_minio_config(),
            Arc::new(StubStorageClient::Works),
            Arc::new(BrokenPublisher),
            store::unread_store().await,
        );

        let result = orchestrator.process(test_encoding_job()).await;

        assert!(
            matches!(result, Err(EncodingError::Publish(_))),
            "{result:?}"
        );
        assert!(!temp_dir.join("test-job-001").exists());
        std::fs::remove_dir_all(&temp_dir).unwrap();
    }

    #[tokio::test]
    async fn process_when_dropped_deletes_job_dir() {
        let config = test_encoding_config();
        let temp_dir = PathBuf::from(&config.temp_dir);
        let job_dir = temp_dir.join("test-job-001");
        let orchestrator = PipelineOrchestrator::new(
            &config,
            &test_minio_config(),
            Arc::new(StubStorageClient::Hangs),
            Arc::new(MockPublisher::new()),
            store::unread_store().await,
        );

        let job_dir_exists = async {
            while !job_dir.exists() {
                tokio::task::yield_now().await;
            }
        };
        tokio::select! {
            _ = orchestrator.process(test_encoding_job()) => panic!("the download should hang"),
            _ = job_dir_exists => {}
        }

        assert!(!job_dir.exists());
        std::fs::remove_dir_all(&temp_dir).unwrap();
    }

    #[tokio::test]
    async fn delete_leftover_job_dirs_keeps_other_entries() {
        let temp_dir = PathBuf::from(test_encoding_config().temp_dir);
        let leftover = temp_dir.join(Uuid::new_v4().to_string());
        let other = temp_dir.join("not-a-job");
        std::fs::create_dir_all(leftover.join("720p")).unwrap();
        std::fs::create_dir_all(&other).unwrap();

        delete_leftover_job_dirs(&temp_dir).await.unwrap();

        assert!(!leftover.exists());
        assert!(other.exists());
        std::fs::remove_dir_all(&temp_dir).unwrap();
    }
}
