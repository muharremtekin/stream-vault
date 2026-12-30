package config

import (
	"reflect"
	"strings"
	"testing"

	"github.com/spf13/viper"
)

const repoConfigPath = "../../config.yaml"

func setRequiredEnv(t *testing.T) {
	t.Helper()
	t.Setenv("SEARCH_RABBITMQ_URL", "amqp://user:pass@rabbitmq:5672/%2f")
}

// assertKeysInFile fails for every struct field without a key in the file.
// Viper applies environment variables only to keys it already knows.
func assertKeysInFile(t *testing.T, file *viper.Viper, typ reflect.Type, prefix string) {
	t.Helper()
	for i := 0; i < typ.NumField(); i++ {
		field := typ.Field(i)
		key := prefix + field.Tag.Get("mapstructure")
		if field.Type.Kind() == reflect.Struct {
			assertKeysInFile(t, file, field.Type, key+".")
		} else if !file.IsSet(key) {
			t.Errorf("config.yaml has no key %q", key)
		}
	}
}

func TestLoad_WithRepoConfigAndSecretEnv_Succeeds(t *testing.T) {
	setRequiredEnv(t)

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if cfg.RabbitMQ.URL != "amqp://user:pass@rabbitmq:5672/%2f" {
		t.Errorf("expected secret from environment, got %q", cfg.RabbitMQ.URL)
	}
	if cfg.OTel.Enabled {
		t.Error("expected tracing to be disabled by default")
	}

	file := viper.New()
	file.SetConfigFile(repoConfigPath)
	if err := file.ReadInConfig(); err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	assertKeysInFile(t, file, reflect.TypeOf(Config{}), "")
}

func TestLoad_WithMissingConfigFile_ReturnsError(t *testing.T) {
	setRequiredEnv(t)
	t.Chdir(t.TempDir())

	_, err := Load("")
	if err == nil || !strings.Contains(err.Error(), "reading config file") {
		t.Fatalf("expected config file error, got %v", err)
	}
}

func TestLoad_WithEnvOverride_UsesEnvironment(t *testing.T) {
	setRequiredEnv(t)
	t.Setenv("SEARCH_ELASTICSEARCH_URL", "http://elasticsearch:9200")

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if cfg.Elasticsearch.URL != "http://elasticsearch:9200" {
		t.Errorf("expected %q, got %q", "http://elasticsearch:9200", cfg.Elasticsearch.URL)
	}
}
