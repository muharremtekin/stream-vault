package proxy

import (
	"context"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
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
	uploadPath  = "/api/stream/upload"
)

// newTestRouter returns the handler of the default routes, with every
// streaming-service request going to the given address.
func newTestRouter(address string, failureThreshold uint32, limits config.ServiceResilienceConfig, uploadTimeout time.Duration) http.Handler {
	res := resilience.New(config.ResilienceConfig{
		CircuitBreaker: config.CBConfig{
			FailureThreshold: failureThreshold,
			SuccessThreshold: 1,
			Timeout:          time.Minute,
		},
		Services: map[string]config.ServiceResilienceConfig{testService: limits},
	}, []string{testService})
	resolver := discovery.NewResolver(nil, map[string]config.ServiceEntry{testService: {URL: address}})

	return NewRouter(DefaultRoutes(), resolver, NewUpstreamManager(config.RetryConfig{}), res, uploadTimeout).Handler()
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

			router := newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{}, time.Minute)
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
			router := newTestRouter(address, 5, config.ServiceResilienceConfig{}, time.Minute)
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

func TestProxyError_OnlyClientCancelIsRecordedAs499(t *testing.T) {
	for name, tc := range map[string]struct {
		path          string
		clientCancels bool
		want          int
	}{
		"client cancels a request": {healthyPath, true, 499},
		"client cancels an upload": {uploadPath, true, 499},
		"service timeout":          {healthyPath, false, http.StatusBadGateway},
		"upload timeout":           {uploadPath, false, http.StatusBadGateway},
	} {
		t.Run(name, func(t *testing.T) {
			ctx, cancel := context.WithCancel(context.Background())
			defer cancel()
			timeout := 50 * time.Millisecond
			if tc.clientCancels {
				timeout = time.Minute
			}
			upstream := startServer(t, http.HandlerFunc(func(_ http.ResponseWriter, r *http.Request) {
				if tc.clientCancels {
					cancel()
				}
				<-r.Context().Done()
			}))
			router := newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{Timeout: timeout}, timeout)
			rec := httptest.NewRecorder()

			router.ServeHTTP(rec, httptest.NewRequestWithContext(ctx, http.MethodPost, tc.path, nil))

			if rec.Code != tc.want {
				t.Errorf("status = %d, want %d", rec.Code, tc.want)
			}
		})
	}
}

func TestProxyError_WhenUpstreamIsUnreachable_Returns502(t *testing.T) {
	upstream := httptest.NewServer(http.NotFoundHandler())
	upstream.Close()
	router := newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{}, time.Minute)
	rec := httptest.NewRecorder()

	router.ServeHTTP(rec, httptest.NewRequest(http.MethodPost, healthyPath, nil))

	if rec.Code != http.StatusBadGateway {
		t.Errorf("status = %d, want 502", rec.Code)
	}
}

// An open breaker would keep a service away after Consul lists it again.
func TestResilientHandler_WhenConsulListsNoInstance_KeepsBreakerClosed(t *testing.T) {
	upstream := startServer(t, http.HandlerFunc(func(http.ResponseWriter, *http.Request) {}))
	host, port, _ := strings.Cut(strings.TrimPrefix(upstream.URL, "http://"), ":")
	var listed atomic.Bool
	consul := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		if listed.Load() {
			_, _ = fmt.Fprintf(w, `[{"Service": {"Address": %q, "Port": %s}}]`, host, port)
			return
		}
		_, _ = io.WriteString(w, "[]")
	}))
	client, err := discovery.NewConsulClient(strings.TrimPrefix(consul.URL, "http://"))
	if err != nil {
		t.Fatalf("NewConsulClient: %v", err)
	}
	res := resilience.New(config.ResilienceConfig{
		CircuitBreaker: config.CBConfig{FailureThreshold: 1, SuccessThreshold: 1, Timeout: time.Minute},
	}, []string{testService, "search-service"})
	router := NewRouter(DefaultRoutes(), discovery.NewResolver(client, nil),
		NewUpstreamManager(config.RetryConfig{}), res, time.Minute).Handler()

	get := func(path string) *httptest.ResponseRecorder {
		rec := httptest.NewRecorder()
		router.ServeHTTP(rec, httptest.NewRequest(http.MethodGet, path, nil))
		return rec
	}
	for range 3 {
		if rec := get(healthyPath); rec.Code != http.StatusBadGateway {
			t.Errorf("status without an instance = %d, want 502", rec.Code)
		}
	}
	if rec := get("/api/search"); !strings.Contains(rec.Body.String(), `"degraded"`) {
		t.Errorf("search without an instance = %d %q, want the degraded answer", rec.Code, rec.Body.String())
	}

	listed.Store(true)
	if rec := get(healthyPath); rec.Code != http.StatusOK {
		t.Errorf("status once Consul lists the service = %d, want 200", rec.Code)
	}
}

func TestResilientHandler_WhenUpstreamBreaksOff_AbortsResponseAndOpensBreaker(t *testing.T) {
	upstream := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		// More than the gateway buffers, so that the client gets a part of it.
		_, _ = w.Write(make([]byte, 64<<10))
		_ = http.NewResponseController(w).Flush()
		panic(http.ErrAbortHandler)
	}))
	router := newTestRouter(upstream.URL, 1, config.ServiceResilienceConfig{}, time.Minute)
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

func TestUploadRoute_WithSlowBody_OutlivesServerAndServiceTimeouts(t *testing.T) {
	const shortTimeout = 100 * time.Millisecond
	upstream := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		body, err := io.ReadAll(r.Body)
		if err != nil || string(body) != "first,last" {
			w.WriteHeader(http.StatusBadRequest)
			return
		}
		w.WriteHeader(http.StatusAccepted)
	}))
	router := newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{Timeout: shortTimeout}, time.Minute)
	gateway := httptest.NewUnstartedServer(withResponseWrappers(router))
	gateway.Config.ReadTimeout = shortTimeout
	gateway.Config.WriteTimeout = shortTimeout
	gateway.Start()
	defer gateway.Close()

	body, bodyWriter := io.Pipe()
	go func() {
		_, _ = io.WriteString(bodyWriter, "first,")
		time.Sleep(3 * shortTimeout)
		_, _ = io.WriteString(bodyWriter, "last")
		bodyWriter.Close()
	}()

	resp, err := http.Post(gateway.URL+uploadPath, "application/octet-stream", body)
	if err != nil {
		t.Fatalf("upload failed: %v", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusAccepted {
		t.Errorf("status = %d, want 202", resp.StatusCode)
	}
}

func TestUploadRoute_WhenUpstreamHangs_EndsAtUploadTimeout(t *testing.T) {
	upstream := startServer(t, http.HandlerFunc(func(_ http.ResponseWriter, r *http.Request) {
		_, _ = io.Copy(io.Discard, r.Body)
		<-r.Context().Done()
	}))
	router := newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{}, 100*time.Millisecond)
	finished := make(chan struct{})
	gateway := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		defer close(finished)
		router.ServeHTTP(w, r)
	}))

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, gateway.URL+uploadPath, strings.NewReader("video"))
	if err != nil {
		t.Fatalf("create request: %v", err)
	}
	go func() {
		if resp, err := http.DefaultClient.Do(req); err == nil {
			resp.Body.Close()
		}
	}()

	select {
	case <-finished:
	case <-time.After(2 * time.Second):
		t.Error("upload still runs after the upload timeout")
	}
}

func TestUploadRoute_WhenUploadsFail_KeepsBreakerClosed(t *testing.T) {
	upstream := startServer(t, http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == uploadPath {
			w.WriteHeader(http.StatusInternalServerError)
		}
	}))
	gateway := startServer(t, newTestRouter(upstream.URL, 1, config.ServiceResilienceConfig{}, time.Minute))

	for range 2 {
		if status := requestStatus(t, http.MethodPost, gateway.URL+uploadPath); status != http.StatusInternalServerError {
			t.Errorf("upload status = %d, want 500 from the upstream", status)
		}
	}
	if status := requestStatus(t, http.MethodGet, gateway.URL+healthyPath); status != http.StatusOK {
		t.Errorf("status after failed uploads = %d, want 200", status)
	}
}

func TestUploadRoute_WhenBulkheadIsFull_Returns503(t *testing.T) {
	started := make(chan struct{})
	release := make(chan struct{})
	upstream := startServer(t, http.HandlerFunc(func(http.ResponseWriter, *http.Request) {
		close(started)
		<-release
	}))
	gateway := startServer(t, newTestRouter(upstream.URL, 5, config.ServiceResilienceConfig{MaxConcurrent: 1}, time.Minute))

	firstStatus := make(chan int, 1)
	go func() {
		resp, err := http.Post(gateway.URL+uploadPath, "application/octet-stream", nil)
		if err != nil {
			firstStatus <- 0
			return
		}
		resp.Body.Close()
		firstStatus <- resp.StatusCode
	}()
	<-started

	if status := requestStatus(t, http.MethodPost, gateway.URL+uploadPath); status != http.StatusServiceUnavailable {
		t.Errorf("second upload status = %d, want 503", status)
	}
	close(release)
	if status := <-firstStatus; status != http.StatusOK {
		t.Errorf("first upload status = %d, want 200", status)
	}
}
