package config

import (
	"fmt"
	"strings"
	"time"

	"github.com/spf13/viper"
)

type Config struct {
	Server   ServerConfig   `mapstructure:"server"`
	Consul   ConsulConfig   `mapstructure:"consul"`
	MinIO    MinIOConfig    `mapstructure:"minio"`
	Redis    RedisConfig    `mapstructure:"redis"`
	RabbitMQ RabbitMQConfig `mapstructure:"rabbitmq"`
	Upload   UploadConfig   `mapstructure:"upload"`
	Logging  LoggingConfig  `mapstructure:"logging"`
	OTel     OTelConfig     `mapstructure:"otel"`
}

// OTelConfig holds OpenTelemetry tracing settings.
type OTelConfig struct {
	Enabled     bool   `mapstructure:"enabled"`
	Endpoint    string `mapstructure:"endpoint"`
	ServiceName string `mapstructure:"service_name"`
	Insecure    bool   `mapstructure:"insecure"`
}

type ServerConfig struct {
	HTTPPort     int           `mapstructure:"http_port"`
	GRPCPort     int           `mapstructure:"grpc_port"`
	ReadTimeout  time.Duration `mapstructure:"read_timeout"`
	WriteTimeout time.Duration `mapstructure:"write_timeout"`
}

type ConsulConfig struct {
	Address             string        `mapstructure:"address"`
	HealthCheckInterval time.Duration `mapstructure:"health_check_interval"`
}

type MinIOConfig struct {
	Endpoint         string `mapstructure:"endpoint"`
	AccessKey        string `mapstructure:"access_key"`
	SecretKey        string `mapstructure:"secret_key"`
	UseSSL           bool   `mapstructure:"use_ssl"`
	RawBucket        string `mapstructure:"raw_bucket"`
	EncodedBucket    string `mapstructure:"encoded_bucket"`
	ThumbnailsBucket string `mapstructure:"thumbnails_bucket"`
}

type RedisConfig struct {
	URL           string        `mapstructure:"url"`
	ProgressTTL   time.Duration `mapstructure:"progress_ttl"`
	ConcurrentTTL time.Duration `mapstructure:"concurrent_ttl"`
}

type RabbitMQConfig struct {
	URL               string `mapstructure:"url"`
	Exchange          string `mapstructure:"exchange"`
	PublishRoutingKey string `mapstructure:"publish_routing_key"`
	ResultQueue       string `mapstructure:"result_queue"`
	Prefetch          int    `mapstructure:"prefetch"`
	WatchExchange     string `mapstructure:"watch_events_exchange"`
	WatchRoutingKey   string `mapstructure:"watch_events_routing_key"`
}

type UploadConfig struct {
	Timeout      time.Duration `mapstructure:"timeout"`
	MaxFileSize  int64         `mapstructure:"max_file_size"`
	AllowedTypes []string      `mapstructure:"allowed_types"`
}

type LoggingConfig struct {
	Level  string `mapstructure:"level"`
	Format string `mapstructure:"format"`
}

// Load reads configuration from config.yaml and environment variables.
// The file is required and is the only place defaults live. Environment
// variables are prefixed with STREAMING_ and use underscores as separators
// (e.g., STREAMING_SERVER_HTTP_PORT=5003).
func Load(configPath string) (*Config, error) {
	v := viper.New()

	if configPath != "" {
		v.SetConfigFile(configPath)
	} else {
		v.SetConfigName("config")
		v.SetConfigType("yaml")
		v.AddConfigPath(".")
		v.AddConfigPath("/etc/streaming")
	}

	if err := v.ReadInConfig(); err != nil {
		return nil, fmt.Errorf("reading config file: %w", err)
	}

	v.SetEnvPrefix("STREAMING")
	v.SetEnvKeyReplacer(strings.NewReplacer(".", "_"))
	v.AutomaticEnv()

	var cfg Config
	if err := v.Unmarshal(&cfg); err != nil {
		return nil, fmt.Errorf("unmarshalling config: %w", err)
	}

	if err := validate(&cfg); err != nil {
		return nil, fmt.Errorf("validating config: %w", err)
	}

	return &cfg, nil
}

func validate(cfg *Config) error {
	if cfg.Server.HTTPPort < 1 || cfg.Server.HTTPPort > 65535 {
		return fmt.Errorf("server.http_port must be between 1 and 65535, got %d", cfg.Server.HTTPPort)
	}
	if cfg.Server.GRPCPort < 1 || cfg.Server.GRPCPort > 65535 {
		return fmt.Errorf("server.grpc_port must be between 1 and 65535, got %d", cfg.Server.GRPCPort)
	}
	if cfg.MinIO.Endpoint == "" {
		return fmt.Errorf("minio.endpoint must not be empty")
	}
	if cfg.Redis.URL == "" {
		return fmt.Errorf("redis.url must not be empty")
	}
	if cfg.MinIO.AccessKey == "" {
		return fmt.Errorf("minio.access_key must not be empty (set STREAMING_MINIO_ACCESS_KEY)")
	}
	if cfg.MinIO.SecretKey == "" {
		return fmt.Errorf("minio.secret_key must not be empty (set STREAMING_MINIO_SECRET_KEY)")
	}
	if cfg.RabbitMQ.URL == "" {
		return fmt.Errorf("rabbitmq.url must not be empty")
	}
	if cfg.Upload.Timeout <= 0 {
		return fmt.Errorf("upload.timeout must be positive, got %s", cfg.Upload.Timeout)
	}
	return nil
}
