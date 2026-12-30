package config

import (
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
)

const (
	repoConfigPath = "../../config.yaml"
	testSecret     = "test-secret-that-is-at-least-32-bytes"
)

func TestLoadOverridesStaticServiceURLsFromEnvironment(t *testing.T) {
	configPath := filepath.Join(t.TempDir(), "config.yaml")
	configContents := []byte(`
jwt:
  secret: test-secret-that-is-at-least-32-bytes
  issuer: streamvault
server:
  port: 8080
  read_timeout: 15s
  write_timeout: 15s
upload:
  timeout: 30m
ratelimit:
  requests_per_second: 100
  burst: 200
  auth_requests_per_second: 0.2
  auth_burst: 10
  redis_url: redis://localhost:6379/0
cors:
  allowed_origins: ["http://localhost:3001"]
consul:
  health_check_interval: 10s
resilience:
  circuit_breaker:
    failure_threshold: 5
    success_threshold: 3
    timeout: 30s
  retry:
    max_retries: 3
    initial_backoff: 100ms
    max_backoff: 2s
    multiplier: 2.0
  default_timeout: 5s
  default_max_concurrent: 30
services:
  user-service:
    url: http://user-service:8080
  catalog-service:
    url: http://catalog-service:5100
  subscription-service:
    url: http://subscription-service:5007
`)
	if err := os.WriteFile(configPath, configContents, 0o600); err != nil {
		t.Fatalf("write config: %v", err)
	}

	t.Setenv("GATEWAY_USER_SERVICE_URL", "http://user-service:18080")
	t.Setenv("GATEWAY_CATALOG_SERVICE_URL", "http://catalog-service:15100")
	t.Setenv("GATEWAY_SUBSCRIPTION_SERVICE_URL", "http://subscription-service:15007")

	cfg, err := Load(configPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}

	tests := map[string]string{
		"user-service":         "http://user-service:18080",
		"catalog-service":      "http://catalog-service:15100",
		"subscription-service": "http://subscription-service:15007",
	}
	for serviceName, expectedURL := range tests {
		if actualURL := cfg.Services[serviceName].URL; actualURL != expectedURL {
			t.Errorf("%s URL = %q, want %q", serviceName, actualURL, expectedURL)
		}
	}
}

func TestLoad_WithMissingConfigFile_ReturnsError(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)
	t.Chdir(t.TempDir())

	_, err := Load("")
	if err == nil || !strings.Contains(err.Error(), "reading config file") {
		t.Fatalf("Load error = %v, want a config file error", err)
	}
}

func TestLoad_WithShortJWTSecret_ReturnsError(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret[:31])

	_, err := Load(repoConfigPath)
	if err == nil || !strings.Contains(err.Error(), "jwt.secret") {
		t.Fatalf("Load error = %v, want a jwt.secret error", err)
	}
}

func TestLoad_WithZeroUploadTimeout_ReturnsError(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)
	t.Setenv("GATEWAY_UPLOAD_TIMEOUT", "0s")

	_, err := Load(repoConfigPath)
	if err == nil || !strings.Contains(err.Error(), "upload.timeout") {
		t.Fatalf("Load error = %v, want an upload.timeout error", err)
	}
}

func TestLoad_WithEveryServiceURLOverride_UsesEnvironment(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)
	overrides := map[string]string{
		"user-service":           "GATEWAY_USER_SERVICE_URL",
		"catalog-service":        "GATEWAY_CATALOG_SERVICE_URL",
		"streaming-service":      "GATEWAY_STREAMING_SERVICE_URL",
		"encoding-service":       "GATEWAY_ENCODING_SERVICE_URL",
		"search-service":         "GATEWAY_SEARCH_SERVICE_URL",
		"recommendation-service": "GATEWAY_RECOMMENDATION_SERVICE_URL",
		"subscription-service":   "GATEWAY_SUBSCRIPTION_SERVICE_URL",
		"notification-service":   "GATEWAY_NOTIFICATION_SERVICE_URL",
	}
	for serviceName, environmentVariable := range overrides {
		t.Setenv(environmentVariable, "http://"+serviceName+":18080")
	}

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}

	if len(cfg.Services) != len(overrides) {
		t.Fatalf("service count = %d, want %d", len(cfg.Services), len(overrides))
	}
	for serviceName := range overrides {
		service := cfg.Services[serviceName]
		if want := "http://" + serviceName + ":18080"; service.URL != want {
			t.Errorf("%s URL = %q, want %q", serviceName, service.URL, want)
		}
		if service.HealthPath == "" {
			t.Errorf("%s health path was lost by the URL override", serviceName)
		}
	}
}

func TestLoad_WithRepoConfigAndSecretEnv_Succeeds(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}

	if cfg.JWT.Issuer != "streamvault" {
		t.Errorf("jwt.issuer = %q, want %q", cfg.JWT.Issuer, "streamvault")
	}
	if cfg.OTel.Enabled {
		t.Error("otel.enabled = true, want false")
	}
	if cfg.OTel.Endpoint != "localhost:4317" {
		t.Errorf("otel.endpoint = %q, want %q", cfg.OTel.Endpoint, "localhost:4317")
	}
	// A URL here would keep the gateway from asking Consul.
	for name, service := range cfg.Services {
		if service.URL != "" {
			t.Errorf("services.%s.url = %q, want it empty", name, service.URL)
		}
	}
}

func TestLoad_WithOriginListFromEnvironment_SplitsOnComma(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)
	t.Setenv("GATEWAY_CORS_ALLOWED_ORIGINS", "http://localhost:3001,https://app.example.com")

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}

	want := []string{"http://localhost:3001", "https://app.example.com"}
	if !slices.Equal(cfg.CORS.AllowedOrigins, want) {
		t.Errorf("cors.allowed_origins = %q, want %q", cfg.CORS.AllowedOrigins, want)
	}
}

// docker-compose.yml always passes the variable, empty when .env does not set it.
func TestLoad_WithEmptyOriginVariable_KeepsConfigFileValue(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)
	t.Setenv("GATEWAY_CORS_ALLOWED_ORIGINS", "")

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}

	want := []string{"http://localhost:3001"}
	if !slices.Equal(cfg.CORS.AllowedOrigins, want) {
		t.Errorf("cors.allowed_origins = %q, want %q", cfg.CORS.AllowedOrigins, want)
	}
}

func TestLoad_WithWildcardOrigin_ReturnsError(t *testing.T) {
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)

	// A path or a space would never equal the Origin header a browser sends.
	for _, origins := range []string{"*", "http://localhost:3001,*", "http://localhost:3001/", "http://a, http://b", ","} {
		t.Setenv("GATEWAY_CORS_ALLOWED_ORIGINS", origins)

		_, err := Load(repoConfigPath)
		if err == nil || !strings.Contains(err.Error(), "cors.allowed_origins") {
			t.Errorf("origins %q: Load error = %v, want a cors.allowed_origins error", origins, err)
		}
	}
}

func TestLoad_WithoutOrigins_ReturnsError(t *testing.T) {
	contents, err := os.ReadFile(repoConfigPath)
	if err != nil {
		t.Fatalf("read config: %v", err)
	}
	edited := strings.Replace(string(contents), `["http://localhost:3001"]`, "[]", 1)
	if edited == string(contents) {
		t.Fatal("config.yaml no longer holds the expected origin list")
	}
	configPath := filepath.Join(t.TempDir(), "config.yaml")
	if err := os.WriteFile(configPath, []byte(edited), 0o600); err != nil {
		t.Fatalf("write config: %v", err)
	}
	t.Setenv("GATEWAY_JWT_SECRET", testSecret)

	_, err = Load(configPath)
	if err == nil || !strings.Contains(err.Error(), "cors.allowed_origins") {
		t.Fatalf("Load error = %v, want a cors.allowed_origins error", err)
	}
}
