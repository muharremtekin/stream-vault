package config

import (
	"reflect"
	"strings"
	"testing"

	"github.com/spf13/viper"
)

const repoConfigPath = "../../config.yaml"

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

func validConfig() *Config {
	return &Config{
		Server:   ServerConfig{HTTPPort: 5008, GRPCPort: 50055},
		MongoDB:  MongoDBConfig{URI: "mongodb://localhost:27017", Database: "streamvault_notifications"},
		RabbitMQ: RabbitMQConfig{URL: "amqp://localhost:5672/%2f"},
		JWT:      JWTConfig{Secret: strings.Repeat("x", MinJWTSecretBytes)},
		SMTP:     SMTPConfig{Host: "localhost", Port: 1025, From: "noreply@streamvault.com"},

		UserService: UserServiceConfig{GRPCAddr: "localhost:50056"},
	}
}

func TestValidateRejectsEmptyJWTSecret(t *testing.T) {
	cfg := validConfig()
	cfg.JWT.Secret = " "

	if err := validate(cfg); err == nil {
		t.Fatal("expected empty JWT secret to fail validation")
	}
}

func TestValidateRejectsShortJWTSecret(t *testing.T) {
	cfg := validConfig()
	cfg.JWT.Secret = strings.Repeat("x", MinJWTSecretBytes-1)

	if err := validate(cfg); err == nil {
		t.Fatal("expected short JWT secret to fail validation")
	}
}

func TestValidateAcceptsJWTSecretAtMinimumLength(t *testing.T) {
	if err := validate(validConfig()); err != nil {
		t.Fatalf("expected valid JWT secret: %v", err)
	}
}

func TestLoad_WithRepoConfigAndSecretEnv_Succeeds(t *testing.T) {
	t.Setenv("NOTIFICATION_JWT_SECRET", strings.Repeat("x", MinJWTSecretBytes))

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
	t.Setenv("NOTIFICATION_JWT_SECRET", "")

	_, err := Load(repoConfigPath)
	if err == nil || !strings.Contains(err.Error(), "jwt.secret") {
		t.Fatalf("expected jwt.secret error, got %v", err)
	}
}

func TestLoad_WithEnvOverride_UsesEnvironment(t *testing.T) {
	t.Setenv("NOTIFICATION_JWT_SECRET", strings.Repeat("x", MinJWTSecretBytes))
	t.Setenv("NOTIFICATION_SMTP_HOST", "mailpit")
	t.Setenv("NOTIFICATION_SMTP_PORT", "2525")
	t.Setenv("NOTIFICATION_USER_SERVICE_GRPC_ADDR", "user-service:50056")

	cfg, err := Load(repoConfigPath)
	if err != nil {
		t.Fatalf("Load returned error: %v", err)
	}
	if cfg.SMTP.Host != "mailpit" || cfg.SMTP.Port != 2525 {
		t.Fatalf("environment not applied: %+v", cfg.SMTP)
	}
	if cfg.UserService.GRPCAddr != "user-service:50056" {
		t.Fatalf("environment not applied: %+v", cfg.UserService)
	}
}

func TestLoad_WithMissingConfigFile_ReturnsError(t *testing.T) {
	t.Chdir(t.TempDir())

	_, err := Load("")
	if err == nil || !strings.Contains(err.Error(), "reading config file") {
		t.Fatalf("Load error = %v, want a config file error", err)
	}
}

func TestLoad_WithEmptySMTPHost_ReturnsError(t *testing.T) {
	cfg := validConfig()
	cfg.SMTP.Host = ""

	if err := validate(cfg); err == nil {
		t.Fatal("expected empty SMTP host to fail validation")
	}
}

func TestLoad_WithEmptyUserServiceAddress_ReturnsError(t *testing.T) {
	cfg := validConfig()
	cfg.UserService.GRPCAddr = ""

	if err := validate(cfg); err == nil {
		t.Fatal("expected empty user-service address to fail validation")
	}
}
