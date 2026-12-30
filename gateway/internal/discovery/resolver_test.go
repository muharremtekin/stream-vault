package discovery

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/streamvault/gateway/internal/config"
)

const (
	testService      = "user-service"
	healthyInstances = `[{"Service": {"Address": "user-service", "Port": 8080}}]`
	noInstances      = `[]`
)

// newTestResolver returns a resolver without a static address for testService.
func newTestResolver(t *testing.T, consul http.HandlerFunc, url string) *Resolver {
	t.Helper()

	srv := httptest.NewServer(consul)
	t.Cleanup(srv.Close)
	client, err := NewConsulClient(strings.TrimPrefix(srv.URL, "http://"))
	if err != nil {
		t.Fatalf("NewConsulClient returned error: %v", err)
	}
	return NewResolver(client, map[string]config.ServiceEntry{testService: {URL: url}})
}

// expireCache makes the next call ask Consul again.
func expireCache(r *Resolver) {
	r.consul.mu.Lock()
	defer r.consul.mu.Unlock()
	for _, cached := range r.consul.cache {
		cached.fetchedAt = time.Time{}
	}
}

func assertResolves(t *testing.T, r *Resolver, want string) {
	t.Helper()
	addr, err := r.Resolve(testService)
	if err != nil {
		t.Fatalf("Resolve returned error: %v", err)
	}
	if addr != want {
		t.Fatalf("Resolve = %q, want %q", addr, want)
	}
}

func TestResolve_WithoutStaticURL_UsesConsul(t *testing.T) {
	r := newTestResolver(t, func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/v1/health/service/"+testService && r.URL.Query().Get("passing") == "1" {
			_, _ = w.Write([]byte(healthyInstances))
		}
	}, "")

	assertResolves(t, r, "user-service:8080")
}

func TestResolve_WithOverride_SkipsConsul(t *testing.T) {
	r := newTestResolver(t, func(_ http.ResponseWriter, r *http.Request) {
		if strings.HasPrefix(r.URL.Path, "/v1/health/") {
			t.Errorf("consul was asked for %s", r.URL.Path)
		}
	}, "http://localhost:5001")

	assertResolves(t, r, "http://localhost:5001")
}

func TestResolve_WhenConsulFails_UsesLastKnownAddress(t *testing.T) {
	var broken atomic.Bool
	r := newTestResolver(t, func(w http.ResponseWriter, _ *http.Request) {
		if broken.Load() {
			http.Error(w, "No cluster leader", http.StatusInternalServerError)
			return
		}
		_, _ = w.Write([]byte(healthyInstances))
	}, "")
	assertResolves(t, r, "user-service:8080")

	broken.Store(true)
	expireCache(r)

	assertResolves(t, r, "user-service:8080")
}

func TestResolve_WhenConsulHangs_UsesLastKnownAddressSoon(t *testing.T) {
	var hangs atomic.Bool
	released := make(chan struct{})
	r := newTestResolver(t, func(w http.ResponseWriter, _ *http.Request) {
		if hangs.Load() {
			<-released
			return
		}
		_, _ = w.Write([]byte(healthyInstances))
	}, "")
	// Registered after the server, so it runs first: Close waits for the handler.
	t.Cleanup(func() { close(released) })
	assertResolves(t, r, "user-service:8080")

	hangs.Store(true)
	expireCache(r)

	start := time.Now()
	assertResolves(t, r, "user-service:8080")
	if waited := time.Since(start); waited > 4*requestTimeout {
		t.Errorf("Resolve took %s, want about %s", waited, requestTimeout)
	}
}

func TestResolve_WithoutHealthyInstance_ForgetsLastKnownAddress(t *testing.T) {
	var answer atomic.Value
	answer.Store(healthyInstances)
	r := newTestResolver(t, func(w http.ResponseWriter, _ *http.Request) {
		body := answer.Load().(string)
		if body == "" {
			http.Error(w, "No cluster leader", http.StatusInternalServerError)
			return
		}
		_, _ = w.Write([]byte(body))
	}, "")
	assertResolves(t, r, "user-service:8080")

	answer.Store(noInstances)
	expireCache(r)
	if addr, err := r.Resolve(testService); err == nil {
		t.Fatalf("Resolve without a healthy instance = %q, want an error", addr)
	}

	// The next failure of Consul must not bring the old address back.
	answer.Store("")
	if addr, err := r.Resolve(testService); err == nil {
		t.Fatalf("Resolve after a consul failure = %q, want an error", addr)
	}
}
