package config

import (
	"fmt"
	"net/url"
	"strings"
	"time"

	"github.com/spf13/viper"
)

// Config holds the complete gateway configuration.
type Config struct {
	Server     ServerConfig            `mapstructure:"server"`
	Upload     UploadConfig            `mapstructure:"upload"`
	JWT        JWTConfig               `mapstructure:"jwt"`
	RateLimit  RateLimitConfig         `mapstructure:"ratelimit"`
	CORS       CORSConfig              `mapstructure:"cors"`
	Consul     ConsulConfig            `mapstructure:"consul"`
	Services   map[string]ServiceEntry `mapstructure:"services"`
	Logging    LoggingConfig           `mapstructure:"logging"`
	OTel       OTelConfig              `mapstructure:"otel"`
	Resilience ResilienceConfig        `mapstructure:"resilience"`
}

// OTelConfig holds OpenTelemetry tracing settings.
type OTelConfig struct {
	Enabled     bool   `mapstructure:"enabled"`
	Endpoint    string `mapstructure:"endpoint"`
	ServiceName string `mapstructure:"service_name"`
	Insecure    bool   `mapstructure:"insecure"`
}

// ServerConfig holds HTTP server settings.
type ServerConfig struct {
	Port         int           `mapstructure:"port"`
	ReadTimeout  time.Duration `mapstructure:"read_timeout"`
	WriteTimeout time.Duration `mapstructure:"write_timeout"`
}

// UploadConfig holds the limits for video uploads.
type UploadConfig struct {
	// Timeout replaces the server and per-service timeouts for an upload.
	Timeout time.Duration `mapstructure:"timeout"`
}

// JWTConfig holds JWT authentication parameters.
type JWTConfig struct {
	Secret string `mapstructure:"secret"`
	Issuer string `mapstructure:"issuer"`
}

// RateLimitConfig holds token bucket rate limiter settings.
type RateLimitConfig struct {
	RequestsPerSecond float64 `mapstructure:"requests_per_second"`
	Burst             int     `mapstructure:"burst"`
	// Stricter limit for login, register and refresh.
	AuthRequestsPerSecond float64 `mapstructure:"auth_requests_per_second"`
	AuthBurst             int     `mapstructure:"auth_burst"`
	RedisURL              string  `mapstructure:"redis_url"`
}

// CORSConfig lists the browser origins that may call the gateway.
type CORSConfig struct {
	AllowedOrigins []string `mapstructure:"allowed_origins"`
}

// ConsulConfig holds Consul service discovery settings.
type ConsulConfig struct {
	Address             string        `mapstructure:"address"`
	HealthCheckInterval time.Duration `mapstructure:"health_check_interval"`
}

// ServiceEntry represents a single upstream service configuration.
type ServiceEntry struct {
	URL         string `mapstructure:"url"`
	HealthPath  string `mapstructure:"health_path"`
	StripPrefix bool   `mapstructure:"strip_prefix"`
}

// LoggingConfig holds structured logging settings.
type LoggingConfig struct {
	Level  string `mapstructure:"level"`
	Format string `mapstructure:"format"`
}

// ResilienceConfig holds circuit breaker, bulkhead, timeout, and retry settings.
type ResilienceConfig struct {
	CircuitBreaker       CBConfig                           `mapstructure:"circuit_breaker"`
	Retry                RetryConfig                        `mapstructure:"retry"`
	DefaultTimeout       time.Duration                      `mapstructure:"default_timeout"`
	DefaultMaxConcurrent int                                `mapstructure:"default_max_concurrent"`
	Services             map[string]ServiceResilienceConfig `mapstructure:"services"`
}

// RetryConfig holds upstream HTTP retry policy settings.
type RetryConfig struct {
	MaxRetries     int           `mapstructure:"max_retries"`
	InitialBackoff time.Duration `mapstructure:"initial_backoff"`
	MaxBackoff     time.Duration `mapstructure:"max_backoff"`
	Multiplier     float64       `mapstructure:"multiplier"`
	JitterFraction float64       `mapstructure:"jitter_fraction"`
}

// CBConfig holds circuit breaker settings shared across all services.
type CBConfig struct {
	FailureThreshold uint32        `mapstructure:"failure_threshold"`
	SuccessThreshold uint32        `mapstructure:"success_threshold"`
	Timeout          time.Duration `mapstructure:"timeout"`
}

// ServiceResilienceConfig holds per-service resilience overrides.
type ServiceResilienceConfig struct {
	Timeout       time.Duration `mapstructure:"timeout"`
	MaxConcurrent int           `mapstructure:"max_concurrent"`
}

// minJWTSecretBytes is the shortest accepted HMAC-SHA256 signing secret.
const minJWTSecretBytes = 32

// Load reads configuration from config.yaml and environment variables.
// The file is required and is the only source of default values.
// Environment variables are prefixed with GATEWAY_ and use underscores as
// separators (e.g., GATEWAY_SERVER_PORT=8080). Upstream URLs are overridden
// with GATEWAY_<SERVICE>_URL (e.g., GATEWAY_USER_SERVICE_URL).
func Load(configPath string) (*Config, error) {
	v := viper.New()

	// Read from config file.
	if configPath != "" {
		v.SetConfigFile(configPath)
	} else {
		v.SetConfigName("config")
		v.SetConfigType("yaml")
		v.AddConfigPath(".")
		v.AddConfigPath("/etc/gateway")
	}

	if err := v.ReadInConfig(); err != nil {
		return nil, fmt.Errorf("reading config file: %w", err)
	}

	// Read from environment variables.
	v.SetEnvPrefix("GATEWAY")
	v.SetEnvKeyReplacer(strings.NewReplacer(".", "_"))
	for name := range v.GetStringMap("services") {
		environmentVariable := "GATEWAY_" + strings.ToUpper(strings.ReplaceAll(name, "-", "_")) + "_URL"
		if err := v.BindEnv("services."+name+".url", environmentVariable); err != nil {
			return nil, fmt.Errorf("binding %s: %w", environmentVariable, err)
		}
	}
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

// validate performs basic sanity checks on the loaded configuration.
func validate(cfg *Config) error {
	if cfg.Server.Port < 1 || cfg.Server.Port > 65535 {
		return fmt.Errorf("server.port must be between 1 and 65535, got %d", cfg.Server.Port)
	}
	if len(cfg.JWT.Secret) < minJWTSecretBytes {
		return fmt.Errorf("jwt.secret must be at least %d bytes, got %d", minJWTSecretBytes, len(cfg.JWT.Secret))
	}
	if cfg.JWT.Issuer == "" {
		return fmt.Errorf("jwt.issuer must not be empty")
	}
	if cfg.RateLimit.RedisURL == "" {
		return fmt.Errorf("ratelimit.redis_url must not be empty")
	}
	if err := validateOrigins(cfg.CORS.AllowedOrigins); err != nil {
		return err
	}
	for name, service := range cfg.Services {
		if service.URL == "" {
			return fmt.Errorf("services.%s.url must not be empty", name)
		}
	}
	return validateLimits(cfg)
}

// validateOrigins accepts only values that can equal a browser's Origin
// header (scheme://host[:port]), which also rules out "*".
func validateOrigins(origins []string) error {
	if len(origins) == 0 {
		return fmt.Errorf("cors.allowed_origins must not be empty")
	}
	for _, origin := range origins {
		parsed, err := url.Parse(origin)
		if err != nil || parsed.Host == "" || origin != parsed.Scheme+"://"+parsed.Host {
			return fmt.Errorf("cors.allowed_origins: %q is not an origin such as http://localhost:3001", origin)
		}
	}
	return nil
}

// validateLimits checks that timeouts and limits are positive.
func validateLimits(cfg *Config) error {
	res := cfg.Resilience
	positive := []struct {
		key   string
		value float64
	}{
		{"server.read_timeout", float64(cfg.Server.ReadTimeout)},
		{"server.write_timeout", float64(cfg.Server.WriteTimeout)},
		{"upload.timeout", float64(cfg.Upload.Timeout)},
		{"ratelimit.requests_per_second", cfg.RateLimit.RequestsPerSecond},
		{"ratelimit.burst", float64(cfg.RateLimit.Burst)},
		{"ratelimit.auth_requests_per_second", cfg.RateLimit.AuthRequestsPerSecond},
		{"ratelimit.auth_burst", float64(cfg.RateLimit.AuthBurst)},
		{"consul.health_check_interval", float64(cfg.Consul.HealthCheckInterval)},
		{"resilience.circuit_breaker.failure_threshold", float64(res.CircuitBreaker.FailureThreshold)},
		{"resilience.circuit_breaker.success_threshold", float64(res.CircuitBreaker.SuccessThreshold)},
		{"resilience.circuit_breaker.timeout", float64(res.CircuitBreaker.Timeout)},
		{"resilience.retry.initial_backoff", float64(res.Retry.InitialBackoff)},
		{"resilience.retry.max_backoff", float64(res.Retry.MaxBackoff)},
		{"resilience.retry.multiplier", res.Retry.Multiplier},
		{"resilience.default_timeout", float64(res.DefaultTimeout)},
		{"resilience.default_max_concurrent", float64(res.DefaultMaxConcurrent)},
	}
	for _, field := range positive {
		if field.value <= 0 {
			return fmt.Errorf("%s must be positive", field.key)
		}
	}
	if res.Retry.MaxRetries < 0 {
		return fmt.Errorf("resilience.retry.max_retries must not be negative")
	}
	// A per-service override of zero means "use the resilience default".
	for name, service := range res.Services {
		if service.Timeout < 0 || service.MaxConcurrent < 0 {
			return fmt.Errorf("resilience.services.%s limits must not be negative", name)
		}
	}
	return nil
}
