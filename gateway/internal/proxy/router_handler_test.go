package proxy

import (
	"context"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/prometheus/client_golang/prometheus/promhttp"
	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"

	"github.com/streamvault/gateway/internal/config"
	"github.com/streamvault/gateway/internal/discovery"
	"github.com/streamvault/gateway/internal/metrics"
	"github.com/streamvault/gateway/internal/middleware"
	"github.com/streamvault/gateway/internal/resilience"
)

const (
	testService = "streaming-service"
	healthyPath = "/api/stream/healthy"
)

// newTestRouter returns the handler of the default routes, with every
// streaming-service request going to the given address.
func newTestRouter(address string, failureThreshold uint32, limits config.ServiceResilienceConfig) http.Handler {
	res := resilience.New(config.ResilienceConfig{
		CircuitBreaker: config.CBConfig{
			FailureThreshold: failureThreshold,
			SuccessThreshold: 1,
			Timeout:          time.Minute,
		},
		Services: map[string]config.ServiceResilienceConfig{testService: limits},
	}, []string{testService})
	resolver := discovery.NewResolver(nil, map[string]config.ServiceEntry{testService: {URL: address}})

	return NewRouter(DefaultRoutes(), resolver, NewUpstreamManager(config.RetryConfig{}), res).Handler()
}

// withResponseWrappers adds what wraps the ResponseWriter or handles panics in
// front of the router in main.go.
func withResponseWrappers(handler http.Handler) http.Handler {
	return otelhttp.NewHandler(
		middleware.Recovery()(metrics.Middleware()(middleware.Logging()(handler))), "gateway")
}

func startServer(t *testing.T, handler http.Handler) *httptest.Server {
	t.Helper()
	server := httptest.NewServer(handler)
	t.Cleanup(server.Close)
	return server
}

func requestStatus(t *testing.T, method, url string) int {
	t.Helper()
	req, err := http.NewRequest(method, url, strings.NewReader(""))
	if err != nil {
		t.Fatalf("create request: %v", err)
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatalf("%s %s: %v", method, url, err)
	}
	defer resp.Body.Close()
	return resp.StatusCode
}

// upstreamTimeouts returns the exported timeout counter, empty while unused.
func upstreamTimeouts() string {
	rec := httptest.NewRecorder()
	promhttp.Handler().ServeHTTP(rec, httptest.NewRequest(http.MethodGet, "/metrics", nil))
	for _, line := range strings.Split(rec.Body.String(), "\n") {
		if strings.HasPrefix(line, "gateway_upstream_timeouts_total{") {
			return line
		}
	}
	return ""
}

// cancelRequest sends a request and cancels it once the upstream has it, or
// once the client has the start of the response.
func cancelRequest(t *testing.T, url string, started <-chan struct{}, midResponse bool) {
	t.Helper()
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		t.Fatalf("create request: %v", err)
	}

	if midResponse {
		resp, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatalf("no response to cancel: %v", err)
		}
		resp.Body.Close()
		if resp.StatusCode != http.StatusOK {
			t.Fatalf("got status %d, want a started response", resp.StatusCode)
		}
		<-started
		return
	}

	go func() {
		<-started
		cancel()
	}()
	if resp, err := http.DefaultClient.Do(req); err == nil {
		resp.Body.Close()
		t.Fatalf("got status %d, want a cancelled request", resp.StatusCode)
	}
}

func TestResilientHandler_WhenClientCancels_KeepsBreakerClosed(t *testing.T) {
	for name, midResponse := range map[string]bool{"before the response": false, "during the response": true} {
		t.Run(name, func(t *testing.T) {
			started := make(chan struct{}, 1)
			upstream := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				if r.URL.Path == healthyPath {
					return
				}
				if midResponse {
					_, _ = io.WriteString(w, "partial")
					_ = http.NewResponseController(w).Flush()
				}
				started <- struct{}{}
				<-r.Context().Done()
			}))

			router := newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{})
			finished := make(chan struct{}, 1)
			gateway := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				defer func() { finished <- struct{}{} }()
				router.ServeHTTP(w, r)
			}))
			timeoutsBefore := upstreamTimeouts()

			for range 10 {
				cancelRequest(t, gateway.URL+"/api/stream/slow", started, midResponse)
				<-finished
			}

			if status := requestStatus(t, http.MethodGet, gateway.URL+healthyPath); status != http.StatusOK {
				t.Errorf("status after 10 cancelled requests = %d, want 200", status)
			}
			if timeouts := upstreamTimeouts(); timeouts != timeoutsBefore {
				t.Errorf("cancelled requests were counted as upstream timeouts: %q", timeouts)
			}
		})
	}
}

func TestResilientHandler_WhenResolveFails_Returns502(t *testing.T) {
	for name, address := range map[string]string{"no address": "", "invalid address": "http://bad host"} {
		t.Run(name, func(t *testing.T) {
			router := newTestRouter(address, 5, config.ServiceResilienceConfig{})
			rec := httptest.NewRecorder()

			router.ServeHTTP(rec, httptest.NewRequest(http.MethodGet, healthyPath, nil))

			if rec.Code != http.StatusBadGateway {
				t.Errorf("status = %d, want 502", rec.Code)
			}
			if !strings.Contains(rec.Body.String(), `"status":502`) {
				t.Errorf("body = %q, want the gateway error format", rec.Body.String())
			}
		})
	}
}

func TestResilientHandler_WhenUpstreamBreaksOff_AbortsResponseAndOpensBreaker(t *testing.T) {
	upstream := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		// More than the gateway buffers, so that the client gets a part of it.
		_, _ = w.Write(make([]byte, 64<<10))
		_ = http.NewResponseController(w).Flush()
		panic(http.ErrAbortHandler)
	}))
	router := newTestRouter(upstream.URL, 1, config.ServiceResilienceConfig{})
	gateway := startServer(t, withResponseWrappers(router))

	resp, err := http.Get(gateway.URL + "/api/stream/broken")
	if err != nil {
		t.Fatalf("no response: %v", err)
	}
	defer resp.Body.Close()
	if _, err := io.Copy(io.Discard, resp.Body); err == nil {
		t.Error("the client took a cut response for a complete one")
	}

	if status := requestStatus(t, http.MethodGet, gateway.URL+healthyPath); status != http.StatusServiceUnavailable {
		t.Errorf("status after the failure = %d, want 503 from the open breaker", status)
	}
}
