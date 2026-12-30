use serde::Serialize;
use std::time::Duration;
use tracing::{info, warn};

use crate::config::ConsulConfig;
use crate::error::{EncodingError, Result};

pub const RETRY_DELAY: Duration = Duration::from_secs(5);

pub struct ConsulClient {
    client: reqwest::Client,
    base_url: String,
    config: ConsulConfig,
    http_port: u16,
}

#[derive(Serialize)]
struct ServiceRegistration {
    #[serde(rename = "ID")]
    id: String,
    #[serde(rename = "Name")]
    name: String,
    #[serde(rename = "Address")]
    address: String,
    #[serde(rename = "Port")]
    port: u16,
    #[serde(rename = "Tags")]
    tags: Vec<String>,
    #[serde(rename = "Check")]
    check: HealthCheck,
}

#[derive(Serialize)]
struct HealthCheck {
    #[serde(rename = "HTTP")]
    http: String,
    #[serde(rename = "Interval")]
    interval: String,
    #[serde(rename = "Timeout")]
    timeout: String,
}

impl ConsulClient {
    pub fn new(config: ConsulConfig, http_port: u16) -> Result<Self> {
        let client = reqwest::Client::builder()
            .timeout(Duration::from_secs(5))
            .build()
            .map_err(EncodingError::Http)?;

        Ok(Self {
            client,
            base_url: format!("http://{}", config.address),
            config,
            http_port,
        })
    }

    /// Tries again until Consul accepts, because Consul may start after this
    /// service. The caller must end this before it calls `deregister`.
    pub async fn register(&self, retry_delay: Duration) {
        while let Err(e) = self.try_register().await {
            warn!(error = %e, "consul registration failed, trying again");
            tokio::time::sleep(retry_delay).await;
        }
        info!(service_id = %self.config.service_name, "registered with consul");
    }

    async fn try_register(&self) -> Result<()> {
        let service_name = &self.config.service_name;

        let registration = ServiceRegistration {
            id: service_name.clone(),
            name: service_name.clone(),
            address: service_name.clone(),
            port: self.http_port,
            tags: vec!["encoding".into(), "api".into(), "v1".into()],
            check: HealthCheck {
                http: format!("http://{}:{}/health/live", service_name, self.http_port),
                interval: format!("{}s", self.config.health_check_interval_secs),
                timeout: "5s".into(),
            },
        };

        let url = format!("{}/v1/agent/service/register", self.base_url);
        let response = self
            .client
            .put(&url)
            .json(&registration)
            .send()
            .await
            .map_err(EncodingError::Http)?;

        if response.status().is_success() {
            Ok(())
        } else {
            let status = response.status();
            let body = response.text().await.unwrap_or_default();
            Err(EncodingError::Consul(format!(
                "registration failed: {} - {}",
                status, body
            )))
        }
    }

    pub async fn deregister(&self) {
        let service_id = &self.config.service_name;
        let url = format!(
            "{}/v1/agent/service/deregister/{}",
            self.base_url, service_id
        );

        match self.client.put(&url).send().await {
            Ok(resp) if resp.status().is_success() => {
                info!(service_id = %service_id, "deregistered from consul");
            }
            Ok(resp) => {
                warn!(status = %resp.status(), "consul deregistration returned error");
            }
            Err(e) => {
                warn!(error = %e, "consul deregistration failed");
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use std::sync::{Arc, Mutex};

    use axum::extract::{Request, State};
    use axum::http::StatusCode;

    use super::*;

    /// A Consul that refuses the first `failures` registrations and records every request.
    struct FakeConsul {
        failures: usize,
        requests: Vec<(String, serde_json::Value)>,
    }

    async fn handle(State(consul): State<Arc<Mutex<FakeConsul>>>, request: Request) -> StatusCode {
        let path = request.uri().path().to_string();
        let body = axum::body::to_bytes(request.into_body(), usize::MAX)
            .await
            .unwrap();
        let mut consul = consul.lock().unwrap();
        consul.requests.push((
            path.clone(),
            serde_json::from_slice(&body).unwrap_or_default(),
        ));
        if path == "/v1/agent/service/register" && consul.failures > 0 {
            consul.failures -= 1;
            return StatusCode::INTERNAL_SERVER_ERROR;
        }
        StatusCode::OK
    }

    async fn start_consul(failures: usize) -> (ConsulClient, Arc<Mutex<FakeConsul>>) {
        let state = Arc::new(Mutex::new(FakeConsul {
            failures,
            requests: Vec::new(),
        }));
        let app = axum::Router::new()
            .fallback(handle)
            .with_state(Arc::clone(&state));
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let config = ConsulConfig {
            address: listener.local_addr().unwrap().to_string(),
            service_name: "encoding-service".into(),
            health_check_interval_secs: 10,
        };
        tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
        (ConsulClient::new(config, 5004).unwrap(), state)
    }

    #[tokio::test]
    async fn test_register_tries_again_until_consul_accepts() {
        let (client, consul) = start_consul(2).await;

        client.register(Duration::from_millis(1)).await;
        client.deregister().await;

        let requests = &consul.lock().unwrap().requests;
        assert_eq!(requests.len(), 4);
        let (path, body) = &requests[2];
        assert_eq!(path, "/v1/agent/service/register");
        assert_eq!(body["ID"], "encoding-service");
        assert_eq!(
            body["Check"]["HTTP"],
            "http://encoding-service:5004/health/live"
        );
        assert_eq!(
            requests[3].0,
            "/v1/agent/service/deregister/encoding-service"
        );
    }
}
