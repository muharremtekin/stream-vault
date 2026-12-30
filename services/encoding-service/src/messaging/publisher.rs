use async_trait::async_trait;
use lapin::options::{BasicPublishOptions, ConfirmSelectOptions, ExchangeDeclareOptions};
use lapin::publisher_confirm::Confirmation;
use lapin::types::FieldTable;
use lapin::{BasicProperties, Connection, ConnectionProperties};
use std::future::Future;
use std::time::Duration;
use tokio::sync::RwLock;
use tracing::{info, warn};

use crate::config::RabbitMQConfig;
use crate::error::{EncodingError, Result};
use crate::messaging::models::EncodingResult;
use crate::telemetry;

/// How long the broker may take to answer. Without a limit a blocked
/// connection would keep the job slot forever.
const BROKER_TIMEOUT: Duration = Duration::from_secs(10);

const CONNECTION_CHECK_INTERVAL: Duration = Duration::from_secs(5);

#[async_trait]
pub trait ResultPublisher: Send + Sync {
    async fn publish_completed(&self, result: EncodingResult) -> Result<()>;
    async fn publish_failed(&self, result: EncodingResult) -> Result<()>;
}

pub struct RabbitMQPublisher {
    connection: RwLock<Connection>,
    config: RabbitMQConfig,
}

impl RabbitMQPublisher {
    pub async fn new(config: RabbitMQConfig) -> Result<Self> {
        let connection = connect(&config).await?;
        info!(exchange = %config.exchange, "rabbitmq publisher ready");

        Ok(Self {
            connection: RwLock::new(connection),
            config,
        })
    }

    #[tracing::instrument(
        skip_all,
        fields(
            messaging.system = "rabbitmq",
            messaging.destination.name = %self.config.exchange,
            messaging.rabbitmq.routing_key = %routing_key,
            messaging.message.id = %result.event_id,
            job.id = %result.job_id,
        ),
        name = "rabbitmq.publish"
    )]
    async fn publish(&self, result: &EncodingResult, routing_key: &str) -> Result<()> {
        let payload = serde_json::to_vec(&envelope(result)?)?;
        let retry_delay = Duration::from_secs(self.config.retry_delay_secs);

        with_retries(self.config.max_retries, retry_delay, || {
            self.publish_once(&payload, routing_key)
        })
        .await?;

        info!(
            job_id = %result.job_id,
            status = %result.status,
            routing_key,
            "published result"
        );
        Ok(())
    }

    async fn publish_once(&self, payload: &[u8], routing_key: &str) -> Result<()> {
        self.ensure_connected().await?;

        let properties = BasicProperties::default()
            .with_content_type("application/json".into())
            .with_delivery_mode(2) // persistent
            .with_headers(telemetry::inject_context());

        let connection = self.connection.read().await;
        let confirmation = in_time(async {
            // One channel per message: on a shared channel lapin could report
            // a returned message on the confirm of another job.
            let channel = connection.create_channel().await?;
            channel
                .confirm_select(ConfirmSelectOptions::default())
                .await?;
            channel
                .basic_publish(
                    &self.config.exchange,
                    routing_key,
                    BasicPublishOptions {
                        mandatory: true,
                        ..Default::default()
                    },
                    payload,
                    properties,
                )
                .await?
                .await
        })
        .await?;

        check_confirmation(confirmation)
    }

    async fn ensure_connected(&self) -> Result<()> {
        if self.is_connected() {
            return Ok(());
        }

        let mut connection = self.connection.write().await;
        // Another task may have reconnected while this one waited for the lock
        if !connection.status().connected() {
            *connection = connect(&self.config).await?;
            info!("rabbitmq publisher reconnected");
        }
        Ok(())
    }

    /// Restores a lost connection in the background. Without this the service
    /// would stay unready until the next job publishes its result.
    pub async fn keep_connected(&self) {
        loop {
            tokio::time::sleep(CONNECTION_CHECK_INTERVAL).await;
            if let Err(e) = self.ensure_connected().await {
                warn!(error = %e, "rabbitmq publisher reconnect failed");
            }
        }
    }

    pub fn is_connected(&self) -> bool {
        // The write lock is only held while a lost connection is replaced
        self.connection
            .try_read()
            .is_ok_and(|connection| connection.status().connected())
    }

    pub async fn close(&self) {
        let connection = self.connection.read().await;
        if let Err(e) = in_time(connection.close(200, "shutdown")).await {
            warn!(error = %e, "error closing publisher connection");
        }
        info!("rabbitmq publisher connection closed");
    }
}

async fn connect(config: &RabbitMQConfig) -> Result<Connection> {
    in_time(async {
        let connection = Connection::connect(&config.url, ConnectionProperties::default()).await?;

        // Declare exchange to be safe (idempotent if already exists)
        connection
            .create_channel()
            .await?
            .exchange_declare(
                &config.exchange,
                lapin::ExchangeKind::Topic,
                ExchangeDeclareOptions {
                    durable: true,
                    passive: false,
                    ..Default::default()
                },
                FieldTable::default(),
            )
            .await?;

        Ok(connection)
    })
    .await
}

async fn in_time<T>(operation: impl Future<Output = lapin::Result<T>>) -> Result<T> {
    match tokio::time::timeout(BROKER_TIMEOUT, operation).await {
        Ok(result) => Ok(result?),
        Err(_) => Err(EncodingError::Internal(
            "rabbitmq did not answer in time".into(),
        )),
    }
}

/// A broker that restarts is away for some seconds. Waiting for it is much
/// cheaper than encoding the video again.
async fn with_retries<F, Fut>(max_retries: u32, delay: Duration, publish: F) -> Result<()>
where
    F: Fn() -> Fut,
    Fut: Future<Output = Result<()>>,
{
    for _ in 0..max_retries {
        match publish().await {
            Ok(()) => return Ok(()),
            Err(e) => warn!(error = %e, "publish failed, retrying"),
        }
        tokio::time::sleep(delay).await;
    }
    publish().await
}

/// Only an accepted message that also reached a queue is published.
fn check_confirmation(confirmation: Confirmation) -> Result<()> {
    match confirmation {
        Confirmation::Ack(None) => Ok(()),
        Confirmation::Ack(Some(_)) => Err(EncodingError::Internal(
            "message was returned, no queue is bound to its routing key".into(),
        )),
        Confirmation::Nack(_) | Confirmation::NotRequested => Err(EncodingError::Internal(
            "broker did not accept the message".into(),
        )),
    }
}

/// Builds the message body: the envelope fields on top, everything else under `data`.
fn envelope(result: &EncodingResult) -> serde_json::Result<serde_json::Value> {
    let mut data = serde_json::to_value(result)?;
    if let Some(fields) = data.as_object_mut() {
        for key in ["event_id", "event_type", "timestamp", "source", "correlation_id"] {
            fields.remove(key);
        }
    }

    Ok(serde_json::json!({
        "eventId": result.event_id,
        "eventType": result.event_type,
        "timestamp": result.timestamp,
        "source": result.source,
        "correlationId": result.correlation_id,
        "data": data,
    }))
}

#[async_trait]
impl ResultPublisher for RabbitMQPublisher {
    async fn publish_completed(&self, result: EncodingResult) -> Result<()> {
        self.publish(&result, &self.config.completed_routing_key)
            .await
    }

    async fn publish_failed(&self, result: EncodingResult) -> Result<()> {
        self.publish(&result, &self.config.failed_routing_key).await
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::messaging::models::{EncodingOutput, EncodingResult};
    use lapin::acker::Acker;
    use lapin::message::{BasicReturnMessage, Delivery};
    use serde_json::Value;
    use std::sync::atomic::{AtomicU32, Ordering};
    use std::sync::Mutex;

    /// Mock publisher that records all publish calls for assertion.
    struct TrackingPublisher {
        completed: Mutex<Vec<EncodingResult>>,
        failed: Mutex<Vec<EncodingResult>>,
    }

    impl TrackingPublisher {
        fn new() -> Self {
            Self {
                completed: Mutex::new(Vec::new()),
                failed: Mutex::new(Vec::new()),
            }
        }
    }

    #[async_trait]
    impl ResultPublisher for TrackingPublisher {
        async fn publish_completed(&self, result: EncodingResult) -> Result<()> {
            self.completed.lock().unwrap().push(result);
            Ok(())
        }
        async fn publish_failed(&self, result: EncodingResult) -> Result<()> {
            self.failed.lock().unwrap().push(result);
            Ok(())
        }
    }

    fn make_result(status: &str) -> EncodingResult {
        EncodingResult {
            event_id: "evt-001".into(),
            event_type: format!("encoding.job.{}", status),
            timestamp: "2024-01-15T10:35:00Z".into(),
            source: "encoding-service".into(),
            correlation_id: "job-001".into(),
            job_id: "job-001".into(),
            content_id: "movie-456".into(),
            status: status.into(),
            outputs: if status == "completed" {
                vec![EncodingOutput {
                    quality: "720p".into(),
                    width: 1280,
                    height: 720,
                    bitrate_kbps: 2800,
                    file_size_bytes: 50_000_000,
                    segment_count: 12,
                    playlist_path: "movie-456/720p/playlist.m3u8".into(),
                }]
            } else {
                vec![]
            },
            duration_seconds: 120,
            error_message: if status == "failed" {
                Some("codec not supported".into())
            } else {
                None
            },
            completed_at: "2024-01-15T10:35:00Z".into(),
            requested_by: "user-789".into(),
        }
    }

    /// Looked up at runtime: the repository root is not at a fixed distance
    /// from the manifest in the Docker test stage.
    fn sample(name: &str) -> Value {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .ancestors()
            .map(|dir| dir.join("proto").join("events").join(name))
            .find(|path| path.is_file())
            .unwrap_or_else(|| panic!("sample {name} not found"));
        serde_json::from_slice(&std::fs::read(path).unwrap()).unwrap()
    }

    /// Both values must have the same field names and JSON types.
    fn assert_same_shape(actual: &Value, expected: &Value, path: &str) {
        match (actual, expected) {
            (Value::Object(actual), Value::Object(expected)) => {
                let mut actual_keys: Vec<_> = actual.keys().collect();
                let mut expected_keys: Vec<_> = expected.keys().collect();
                actual_keys.sort();
                expected_keys.sort();
                assert_eq!(actual_keys, expected_keys, "fields of {path}");

                for (key, value) in actual {
                    assert_same_shape(value, &expected[key], &format!("{path}.{key}"));
                }
            }
            (Value::Array(actual), Value::Array(expected)) => {
                assert!(!actual.is_empty(), "{path} is empty");
                for value in actual {
                    assert_same_shape(value, &expected[0], &format!("{path}[]"));
                }
            }
            _ => assert_eq!(
                std::mem::discriminant(actual),
                std::mem::discriminant(expected),
                "type of {path}"
            ),
        }
    }

    #[test]
    fn encoding_result_completed_matches_sample() {
        let message = envelope(&make_result("completed")).unwrap();
        let expected = sample("encoding.job.completed.json");

        assert_same_shape(&message, &expected, "message");
        assert_eq!(message["eventType"], expected["eventType"]);
        assert_eq!(message["source"], expected["source"]);
        assert_eq!(message["data"]["requested_by"], "user-789");
    }

    #[test]
    fn encoding_result_failed_matches_sample() {
        let message = envelope(&make_result("failed")).unwrap();
        let expected = sample("encoding.job.failed.json");

        assert_same_shape(&message, &expected, "message");
        assert_eq!(message["eventType"], expected["eventType"]);
        assert_eq!(message["data"]["error_message"], "codec not supported");
    }

    #[test]
    fn check_confirmation_when_nacked_returns_error() {
        assert!(check_confirmation(Confirmation::Ack(None)).is_ok());
        assert!(check_confirmation(Confirmation::Nack(None)).is_err());
    }

    /// The broker also acks a message that no queue received.
    #[test]
    fn check_confirmation_when_returned_returns_error() {
        let returned = BasicReturnMessage {
            delivery: Delivery {
                delivery_tag: 0,
                exchange: "encoding".into(),
                routing_key: "job.completed".into(),
                redelivered: false,
                properties: BasicProperties::default(),
                data: Vec::new(),
                acker: Acker::default(),
            },
            reply_code: 312,
            reply_text: "NO_ROUTE".into(),
        };

        assert!(check_confirmation(Confirmation::Ack(Some(Box::new(returned)))).is_err());
    }

    /// Without confirm mode the broker never answers, so nothing was confirmed.
    #[test]
    fn check_confirmation_without_confirm_mode_returns_error() {
        assert!(check_confirmation(Confirmation::NotRequested).is_err());
    }

    /// Fails the first `failures` publishes and returns the number of attempts.
    async fn attempts_with(failures: u32, max_retries: u32) -> (Result<()>, u32) {
        let attempts = AtomicU32::new(0);
        let result = with_retries(max_retries, Duration::ZERO, || async {
            if attempts.fetch_add(1, Ordering::SeqCst) < failures {
                Err(EncodingError::Internal("broker is away".into()))
            } else {
                Ok(())
            }
        })
        .await;
        (result, attempts.into_inner())
    }

    #[tokio::test]
    async fn with_retries_when_broker_returns_publishes_once() {
        let (result, attempts) = attempts_with(2, 3).await;

        assert!(result.is_ok());
        assert_eq!(attempts, 3);
    }

    #[tokio::test]
    async fn with_retries_when_always_failing_stops_after_limit() {
        let (result, attempts) = attempts_with(u32::MAX, 3).await;

        assert!(result.is_err());
        assert_eq!(attempts, 4);
    }

    #[tokio::test]
    async fn publish_completed_records_result() {
        let publisher = TrackingPublisher::new();
        let result = make_result("completed");

        publisher.publish_completed(result).await.unwrap();

        let calls = publisher.completed.lock().unwrap();
        assert_eq!(calls.len(), 1);
        assert_eq!(calls[0].status, "completed");
        assert_eq!(calls[0].job_id, "job-001");
        assert_eq!(calls[0].content_id, "movie-456");
        assert_eq!(calls[0].outputs.len(), 1);
        assert_eq!(calls[0].outputs[0].quality, "720p");
        assert!(calls[0].error_message.is_none());
    }

    #[tokio::test]
    async fn publish_failed_records_result() {
        let publisher = TrackingPublisher::new();
        let result = make_result("failed");

        publisher.publish_failed(result).await.unwrap();

        let calls = publisher.failed.lock().unwrap();
        assert_eq!(calls.len(), 1);
        assert_eq!(calls[0].status, "failed");
        assert_eq!(calls[0].job_id, "job-001");
        assert_eq!(calls[0].outputs.len(), 0);
        assert_eq!(
            calls[0].error_message.as_deref(),
            Some("codec not supported")
        );
    }

    #[tokio::test]
    async fn publish_completed_and_failed_are_independent() {
        let publisher = TrackingPublisher::new();

        publisher
            .publish_completed(make_result("completed"))
            .await
            .unwrap();
        publisher
            .publish_failed(make_result("failed"))
            .await
            .unwrap();

        assert_eq!(publisher.completed.lock().unwrap().len(), 1);
        assert_eq!(publisher.failed.lock().unwrap().len(), 1);
    }

    #[tokio::test]
    async fn publish_result_event_envelope_fields() {
        let publisher = TrackingPublisher::new();
        let result = make_result("completed");

        publisher.publish_completed(result).await.unwrap();

        let calls = publisher.completed.lock().unwrap();
        assert_eq!(calls[0].event_id, "evt-001");
        assert_eq!(calls[0].event_type, "encoding.job.completed");
        assert_eq!(calls[0].source, "encoding-service");
        assert_eq!(calls[0].correlation_id, "job-001");
    }
}
