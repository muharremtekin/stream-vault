use serde::Deserialize;

#[derive(Debug, Clone, Deserialize)]
pub struct Config {
    pub server: ServerConfig,
    pub consul: ConsulConfig,
    pub minio: MinIOConfig,
    pub rabbitmq: RabbitMQConfig,
    pub redis: RedisConfig,
    pub encoding: EncodingConfig,
    pub logging: LoggingConfig,
    pub telemetry: TelemetryConfig,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ServerConfig {
    pub http_port: u16,
    pub grpc_port: u16,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ConsulConfig {
    pub address: String,
    pub service_name: String,
    pub health_check_interval_secs: u64,
}

#[derive(Debug, Clone, Deserialize)]
pub struct MinIOConfig {
    pub endpoint: String,
    pub access_key: String,
    pub secret_key: String,
    pub use_ssl: bool,
    pub raw_bucket: String,
    pub encoded_bucket: String,
    pub thumbnails_bucket: String,
    pub region: String,
}

#[derive(Debug, Clone, Deserialize)]
pub struct RabbitMQConfig {
    pub url: String,
    pub jobs_queue: String,
    pub exchange: String,
    pub completed_routing_key: String,
    pub failed_routing_key: String,
    pub prefetch: u16,
    pub max_retries: u32,
    pub retry_delay_secs: u64,
}

#[derive(Debug, Clone, Deserialize)]
pub struct RedisConfig {
    pub url: String,
}

#[derive(Debug, Clone, Deserialize)]
pub struct EncodingConfig {
    pub temp_dir: String,
    pub ffmpeg_path: String,
    pub ffprobe_path: String,
    pub max_concurrent_jobs: usize,
    pub max_concurrent_ffmpeg: usize,
    pub ffmpeg_timeout_secs: u64,
}

#[derive(Debug, Clone, Deserialize)]
pub struct LoggingConfig {
    pub level: String,
    pub format: String,
}

#[derive(Debug, Clone, Deserialize)]
pub struct TelemetryConfig {
    pub enabled: bool,
    pub endpoint: String,
    pub service_name: String,
    pub insecure: bool,
}

pub fn load() -> anyhow::Result<Config> {
    let cfg = config::Config::builder()
        // File source
        .add_source(config::File::with_name("config").required(true))
        // Environment variables: ENCODING_MINIO__ACCESS_KEY, ENCODING_RABBITMQ__URL, etc.
        // Use "__" (double underscore) as hierarchy separator so single underscores
        // in field names (access_key, secret_key, etc.) are preserved.
        .add_source(
            config::Environment::with_prefix("ENCODING")
                .prefix_separator("_")
                .separator("__")
                .try_parsing(true),
        )
        .build()?;

    let cfg: Config = cfg.try_deserialize()?;
    validate(&cfg)?;
    Ok(cfg)
}

fn validate(cfg: &Config) -> anyhow::Result<()> {
    if cfg.minio.access_key.is_empty() {
        anyhow::bail!("minio.access_key is required (set ENCODING_MINIO__ACCESS_KEY)");
    }
    if cfg.minio.secret_key.is_empty() {
        anyhow::bail!("minio.secret_key is required (set ENCODING_MINIO__SECRET_KEY)");
    }
    if cfg.rabbitmq.url.is_empty() {
        anyhow::bail!("rabbitmq.url is required (set ENCODING_RABBITMQ__URL)");
    }
    if cfg.redis.url.is_empty() {
        anyhow::bail!("redis.url is required (set ENCODING_REDIS__URL)");
    }
    if cfg.encoding.max_concurrent_jobs == 0 {
        anyhow::bail!("encoding.max_concurrent_jobs must be at least 1");
    }
    if cfg.encoding.max_concurrent_jobs > u16::MAX as usize {
        anyhow::bail!(
            "encoding.max_concurrent_jobs must not exceed {}",
            u16::MAX
        );
    }
    if cfg.encoding.max_concurrent_ffmpeg == 0 {
        anyhow::bail!("encoding.max_concurrent_ffmpeg must be at least 1");
    }
    if cfg.encoding.ffmpeg_timeout_secs == 0 {
        anyhow::bail!("encoding.ffmpeg_timeout_secs must be at least 1");
    }
    Ok(())
}

/// The repository's `config.toml` with dummy secrets, independent of the environment.
#[cfg(test)]
pub(crate) fn test_config() -> Config {
    let mut cfg: Config = config::Config::builder()
        .add_source(config::File::from_str(
            include_str!("../config.toml"),
            config::FileFormat::Toml,
        ))
        .build()
        .and_then(config::Config::try_deserialize)
        .expect("config.toml must define every field");
    cfg.minio.access_key = "test-access-key".to_string();
    cfg.minio.secret_key = "test-secret-key".to_string();
    cfg
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn load_with_empty_minio_secret_fails() {
        let mut cfg = test_config();
        assert!(validate(&cfg).is_ok());

        cfg.minio.secret_key.clear();

        let err = validate(&cfg).unwrap_err();
        assert!(err.to_string().contains("minio.secret_key"));
    }

    #[test]
    fn load_with_zero_ffmpeg_limits_fails() {
        let mut cfg = test_config();
        cfg.encoding.max_concurrent_ffmpeg = 0;
        let err = validate(&cfg).unwrap_err();
        assert!(err.to_string().contains("encoding.max_concurrent_ffmpeg"));

        let mut cfg = test_config();
        cfg.encoding.ffmpeg_timeout_secs = 0;
        let err = validate(&cfg).unwrap_err();
        assert!(err.to_string().contains("encoding.ffmpeg_timeout_secs"));
    }
}
