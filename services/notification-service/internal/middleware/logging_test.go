package middleware

import (
	"bufio"
	"net"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"
)

type hijackableResponseWriter struct {
	header   http.Header
	hijacked bool
}

func (w *hijackableResponseWriter) Header() http.Header {
	if w.header == nil {
		w.header = make(http.Header)
	}
	return w.header
}

func (w *hijackableResponseWriter) Write(body []byte) (int, error) { return len(body), nil }
func (w *hijackableResponseWriter) WriteHeader(int)                {}

func (w *hijackableResponseWriter) Hijack() (net.Conn, *bufio.ReadWriter, error) {
	w.hijacked = true
	return nil, nil, nil
}

func TestResponseRecorderPreservesHijacker(t *testing.T) {
	underlying := &hijackableResponseWriter{}
	recorder := newResponseRecorder(underlying)

	if _, ok := any(recorder).(http.Hijacker); !ok {
		t.Fatal("response recorder must implement http.Hijacker")
	}
	if _, _, err := recorder.Hijack(); err != nil {
		t.Fatalf("unexpected hijack error: %v", err)
	}
	if !underlying.hijacked {
		t.Fatal("hijack was not delegated to the underlying writer")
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
