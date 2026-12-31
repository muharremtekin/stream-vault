package middleware

import (
	"bufio"
	"fmt"
	"net"
	"net/http"
	"time"

	"github.com/rs/zerolog/log"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"
)

type responseRecorder struct {
	http.ResponseWriter
	statusCode   int
	bytesWritten int
}

func newResponseRecorder(w http.ResponseWriter) *responseRecorder {
	return &responseRecorder{ResponseWriter: w, statusCode: http.StatusOK}
}

func (r *responseRecorder) WriteHeader(code int) {
	r.statusCode = code
	r.ResponseWriter.WriteHeader(code)
}

func (r *responseRecorder) Write(b []byte) (int, error) {
	n, err := r.ResponseWriter.Write(b)
	r.bytesWritten += n
	return n, err
}

func (r *responseRecorder) Unwrap() http.ResponseWriter {
	return r.ResponseWriter
}

// Hijack preserves WebSocket upgrade support through the logging wrapper.
func (r *responseRecorder) Hijack() (net.Conn, *bufio.ReadWriter, error) {
	hijacker, ok := r.ResponseWriter.(http.Hijacker)
	if !ok {
		return nil, nil, fmt.Errorf("underlying response writer does not implement http.Hijacker")
	}
	return hijacker.Hijack()
}

func Logging() func(http.Handler) http.Handler {
	return func(next http.Handler) http.Handler {
		return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			start := time.Now()
			rec := newResponseRecorder(w)
			span := trace.SpanFromContext(r.Context())
			if r.URL.Query().Has("token") {
				// otelhttp has recorded the query with the access token of the WebSocket
				span.SetAttributes(attribute.String("url.query", "[REDACTED]"))
			}

			next.ServeHTTP(rec, r)

			latency := time.Since(start)
			traceID := ""
			spanID := ""
			if span.SpanContext().HasTraceID() {
				traceID = span.SpanContext().TraceID().String()
			}
			if span.SpanContext().HasSpanID() {
				spanID = span.SpanContext().SpanID().String()
			}

			logger := log.With().
				Str("method", r.Method).
				Str("path", r.URL.Path).
				Int("status", rec.statusCode).
				Dur("latency", latency).
				Int("bytes", rec.bytesWritten).
				Str("correlation_id", r.Header.Get(CorrelationHeader)).
				Str("trace_id", traceID).
				Str("span_id", spanID).
				Logger()

			switch {
			case rec.statusCode >= 500:
				logger.Error().Msg("request completed")
			case rec.statusCode >= 400:
				logger.Warn().Msg("request completed")
			default:
				logger.Info().Msg("request completed")
			}
		})
	}
}
