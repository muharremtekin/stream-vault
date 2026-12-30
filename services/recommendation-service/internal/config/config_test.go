package config

import (
	"reflect"
	"strings"
	"testing"

	"github.com/spf13/viper"
)

const (
	repoConfigPath  = "../../config.yaml"
	testPostgresURL = "postgres://user:secret@localhost:5432/recommendations"
)

// assertKeys fails for every Config field that has no key in the config file.
// Viper applies environment overrides only to keys it already knows.
func assertKeys(t *testing.T, v *viper.Viper, typ reflect.Type, prefix string) {
	t.Helper()

	for i := range typ.NumField() {
		field := typ.Field(i)
		key := prefix + field.Tag.Get("mapstructure")
		if field.Type.Kind() == reflect.Struct {
			assertKeys(t, v, field.Type, key+".")
		} else if !v.IsSet(key) {
			t.Errorf("config.yaml has no key %q", key)
		}
	}
}

func TestLoad_WithRepoConfigAndSecretEnv_Succeeds(t *testing.T) {
	t.Setenv("RECOMMENDATION_POSTGRES_URL", testPostgresURL)

	if _, err := Load(repoConfigPath); err != nil {
		t.Fatalf("Load returned error: %v", err)
	}

	v := viper.New()
	v.SetConfigFile(repoConfigPath)
	if err := v.ReadInConfig(); err != nil {
		t.Fatalf("reading repo config: %v", err)
	}
	assertKeys(t, v, reflect.TypeOf(Config{}), "")
}

func TestLoad_WithMissingRequiredSecret_ReturnsError(t *testing.T) {
	t.Setenv("RECOMMENDATION_POSTGRES_URL", "")

	_, err := Load(repoConfigPath)
	if err == nil || !strings.Contains(err.Error(), "postgres.url") {
		t.Fatalf("expected postgres.url error, got %v", err)
	}
}

func TestLoad_WithEnvOverride_UsesEnvironment(t *testing.T) {
	t.Setenv("RECOMMENDATION_POSTGRES_URL", testPostgresURL)
	t.Setenv("RECOMMENDATION_REDIS_URL", "redis://redis:6379/4")
	t.Setenv("RECOMMENDATION_OTEL_ENABLED", "true")

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}
	if cfg.Postgres.URL != testPostgresURL || cfg.Redis.URL != "redis://redis:6379/4" || !cfg.OTel.Enabled {
		t.Fatalf("environment not applied: %+v", cfg)
	}
}

func TestLoad_WithMissingConfigFile_ReturnsError(t *testing.T) {
	t.Chdir(t.TempDir())

	_, err := Load("")
	if err == nil || !strings.Contains(err.Error(), "reading config file") {
		t.Fatalf("Load error = %v, want a config file error", err)
	}
}
