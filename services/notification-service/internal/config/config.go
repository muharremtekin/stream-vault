package config

import (
	"fmt"
	"strings"
	"time"

	"github.com/spf13/viper"
)

const MinJWTSecretBytes = 32

type Config struct {
	Server    ServerConfig    `mapstructure:"server"`
	Consul    ConsulConfig    `mapstructure:"consul"`
	MongoDB   MongoDBConfig   `mapstructure:"mongodb"`
	RabbitMQ  RabbitMQConfig  `mapstructure:"rabbitmq"`
	WebSocket WebSocketConfig `mapstructure:"websocket"`
	JWT       JWTConfig       `mapstructure:"jwt"`
	SMTP      SMTPConfig      `mapstructure:"smtp"`
	Logging   LoggingConfig   `mapstructure:"logging"`
	OTel      OTelConfig      `mapstructure:"otel"`

	UserService UserServiceConfig `mapstructure:"user_service"`
}

// UserServiceConfig holds the gRPC address of user-service.
type UserServiceConfig struct {
	GRPCAddr string `mapstructure:"grpc_addr"`
}

// OTelConfig holds OpenTelemetry tracing settings.
type OTelConfig struct {
	Enabled     bool   `mapstructure:"enabled"`
	Endpoint    string `mapstructure:"endpoint"`
	ServiceName string `mapstructure:"service_name"`
	Insecure    bool   `mapstructure:"insecure"`
}

type JWTConfig struct {
	Secret string `mapstructure:"secret"`
	Issuer string `mapstructure:"issuer"`
}

// SMTPConfig holds outgoing mail settings.
type SMTPConfig struct {
	Host string `mapstructure:"host"`
	Port int    `mapstructure:"port"`
	From string `mapstructure:"from"`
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

type MongoDBConfig struct {
	URI      string `mapstructure:"uri"`
	Database string `mapstructure:"database"`
}

type RabbitMQConfig struct {
	URL               string `mapstructure:"url"`
	SubscriptionQueue string `mapstructure:"subscription_queue"`
	EncodingQueue     string `mapstructure:"encoding_queue"`
	ContentQueue      string `mapstructure:"content_queue"`
	Prefetch          int    `mapstructure:"prefetch"`
}

type WebSocketConfig struct {
	ReadBufferSize        int           `mapstructure:"read_buffer_size"`
	WriteBufferSize       int           `mapstructure:"write_buffer_size"`
	PingInterval          time.Duration `mapstructure:"ping_interval"`
	PongTimeout           time.Duration `mapstructure:"pong_timeout"`
	MaxConnectionsPerUser int           `mapstructure:"max_connections_per_user"`
}

type LoggingConfig struct {
	Level  string `mapstructure:"level"`
	Format string `mapstructure:"format"`
}

// Load reads configuration from config.yaml and environment variables.
// The file is required and is the only source of default values.
// Environment variables are prefixed with NOTIFICATION_ and use underscores
// as separators (e.g., NOTIFICATION_SERVER_HTTP_PORT=5008).
func Load(configPath string) (*Config, error) {
	v := viper.New()

	if configPath != "" {
		v.SetConfigFile(configPath)
	} else {
		v.SetConfigName("config")
		v.SetConfigType("yaml")
		v.AddConfigPath(".")
		v.AddConfigPath("/etc/notification")
	}

	if err := v.ReadInConfig(); err != nil {
		return nil, fmt.Errorf("reading config file: %w", err)
	}

	v.SetEnvPrefix("NOTIFICATION")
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
	if cfg.MongoDB.URI == "" {
		return fmt.Errorf("mongodb.uri must not be empty")
	}
	if cfg.MongoDB.Database == "" {
		return fmt.Errorf("mongodb.database must not be empty")
	}
	if cfg.RabbitMQ.URL == "" {
		return fmt.Errorf("rabbitmq.url must not be empty")
	}
	if cfg.SMTP.Host == "" {
		return fmt.Errorf("smtp.host must not be empty")
	}
	if cfg.SMTP.Port < 1 || cfg.SMTP.Port > 65535 {
		return fmt.Errorf("smtp.port must be between 1 and 65535, got %d", cfg.SMTP.Port)
	}
	if cfg.SMTP.From == "" {
		return fmt.Errorf("smtp.from must not be empty")
	}
	if cfg.UserService.GRPCAddr == "" {
		return fmt.Errorf("user_service.grpc_addr must not be empty")
	}
	if strings.TrimSpace(cfg.JWT.Secret) == "" {
		return fmt.Errorf("jwt.secret must not be empty")
	}
	if len([]byte(cfg.JWT.Secret)) < MinJWTSecretBytes {
		return fmt.Errorf("jwt.secret must be at least %d bytes", MinJWTSecretBytes)
	}
	return nil
}
