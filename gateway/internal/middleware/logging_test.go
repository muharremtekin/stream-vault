package middleware

import (
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"testing"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"
)

func TestRedactSensitiveQuery(t *testing.T) {
	raw := "window=week&limit=10&token=do-not-log&REFRESH_TOKEN=also-secret"
	redacted := redactSensitiveQuery(raw)

	if strings.Contains(redacted, "do-not-log") || strings.Contains(redacted, "also-secret") {
		t.Fatalf("sensitive query value was not redacted: %q", redacted)
	}

	values, err := url.ParseQuery(redacted)
	if err != nil {
		t.Fatalf("redacted query is invalid: %v", err)
	}
	if values.Get("window") != "week" || values.Get("limit") != "10" {
		t.Fatalf("non-sensitive query values changed: %q", redacted)
	}
	if values.Get("token") != "[REDACTED]" || values.Get("REFRESH_TOKEN") != "[REDACTED]" {
		t.Fatalf("sensitive query values were not replaced: %q", redacted)
	}
}

func TestRedactSensitiveQuery_InvalidEncoding(t *testing.T) {
	if got := redactSensitiveQuery("token=%zz"); got != "[invalid query]" {
		t.Fatalf("expected invalid query marker, got %q", got)
	}
}

func TestLogging_WithToken_KeepsItOutOfTheTrace(t *testing.T) {
	spans := tracetest.NewSpanRecorder()
	next := http.HandlerFunc(func(http.ResponseWriter, *http.Request) {})
	handler := otelhttp.NewHandler(Logging()(next), "test",
		otelhttp.WithTracerProvider(sdktrace.NewTracerProvider(sdktrace.WithSpanProcessor(spans))))

	handler.ServeHTTP(httptest.NewRecorder(), httptest.NewRequest("GET", "/ws/notifications?token=do-not-trace", nil))

	if len(spans.Ended()) != 1 {
		t.Fatalf("expected one span, got %d", len(spans.Ended()))
	}
	for _, attr := range spans.Ended()[0].Attributes() {
		if strings.Contains(attr.Value.Emit(), "do-not-trace") {
			t.Fatalf("the token is in the trace: %s", attr.Key)
		}
	}
}
