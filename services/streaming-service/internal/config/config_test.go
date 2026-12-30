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
	t.Setenv("STREAMING_MINIO_ACCESS_KEY", "test-access-key")
	t.Setenv("STREAMING_MINIO_SECRET_KEY", "test-secret-key")
	t.Setenv("STREAMING_RABBITMQ_URL", "amqp://user:pass@rabbitmq:5672/%2f")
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
	if cfg.MinIO.SecretKey != "test-secret-key" {
		t.Errorf("expected secret from environment, got %q", cfg.MinIO.SecretKey)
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

func TestLoad_WithMissingRequiredSecret_ReturnsError(t *testing.T) {
	for _, tc := range []struct{ env, field string }{
		{"STREAMING_MINIO_ACCESS_KEY", "minio.access_key"},
		{"STREAMING_MINIO_SECRET_KEY", "minio.secret_key"},
	} {
		t.Run(tc.field, func(t *testing.T) {
			setRequiredEnv(t)
			// Viper ignores empty variables, so the empty value from the file applies.
			t.Setenv(tc.env, "")

			_, err := Load(repoConfigPath)
			if err == nil || !strings.Contains(err.Error(), tc.field) {
				t.Fatalf("expected error naming %s, got %v", tc.field, err)
			}
		})
	}
}

func TestLoad_WithEnvOverride_UsesEnvironment(t *testing.T) {
	setRequiredEnv(t)
	t.Setenv("STREAMING_MINIO_ENDPOINT", "minio:9000")

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if cfg.MinIO.Endpoint != "minio:9000" {
		t.Errorf("expected %q, got %q", "minio:9000", cfg.MinIO.Endpoint)
	}
}

func TestLoad_WithNonPositiveUploadTimeout_ReturnsError(t *testing.T) {
	setRequiredEnv(t)
	t.Setenv("STREAMING_UPLOAD_TIMEOUT", "0s")

	_, err := Load(repoConfigPath)
	if err == nil || !strings.Contains(err.Error(), "upload.timeout") {
		t.Fatalf("expected error naming upload.timeout, got %v", err)
	}
}
