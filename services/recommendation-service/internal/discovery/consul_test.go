package discovery

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	consul "github.com/hashicorp/consul/api"
)

// fakeConsul refuses the first failures registrations. It reports every
// request path, and the body of the registration it accepts.
func fakeConsul(t *testing.T, failures int) (client *ConsulClient, paths <-chan string, accepted <-chan consul.AgentServiceRegistration) {
	t.Helper()

	requests := make(chan string, 1000)
	registrations := make(chan consul.AgentServiceRegistration, 1)
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		requests <- r.URL.Path
		if r.URL.Path != "/v1/agent/service/register" {
			return
		}
		if failures > 0 {
			failures--
			http.Error(w, "not ready", http.StatusInternalServerError)
			return
		}
		var reg consul.AgentServiceRegistration
		if err := json.NewDecoder(r.Body).Decode(&reg); err != nil {
			t.Errorf("decoding registration: %v", err)
		}
		registrations <- reg
	}))
	t.Cleanup(srv.Close)

	client, err := NewConsulClient(strings.TrimPrefix(srv.URL, "http://"))
	if err != nil {
		t.Fatalf("NewConsulClient returned error: %v", err)
	}
	client.retryDelay = time.Millisecond
	return client, requests, registrations
}

func receive[T any](t *testing.T, ch <-chan T) T {
	t.Helper()
	select {
	case v := <-ch:
		return v
	case <-time.After(5 * time.Second):
		t.Fatal("consul received no request")
		panic("unreachable")
	}
}

func TestRegister_WhenConsulFailsAtFirst_TriesAgainUntilAccepted(t *testing.T) {
	client, _, accepted := fakeConsul(t, 2)

	client.Register("recommendation-service", 5000, 10*time.Second)

	reg := receive(t, accepted)
	if reg.ID != "recommendation-service" || reg.Name != "recommendation-service" {
		t.Errorf("registered id = %q, name = %q, want the service name for both", reg.ID, reg.Name)
	}
	if want := "http://recommendation-service:5000/health/live"; reg.Check.HTTP != want {
		t.Errorf("health check = %q, want %q", reg.Check.HTTP, want)
	}
	if err := client.Deregister(); err != nil {
		t.Errorf("Deregister returned error: %v", err)
	}
}

func TestDeregister_WhileRegistrationRetries_EndsRetriesFirst(t *testing.T) {
	client, paths, _ := fakeConsul(t, 1<<30)
	client.Register("recommendation-service", 5000, 10*time.Second)
	receive(t, paths)

	if err := client.Deregister(); err != nil {
		t.Fatalf("Deregister returned error: %v", err)
	}

	select {
	case <-client.done:
	default:
		t.Error("registration still runs after Deregister")
	}
	last := ""
	for len(paths) > 0 {
		last = <-paths
	}
	if want := "/v1/agent/service/deregister/recommendation-service"; last != want {
		t.Errorf("last request = %q, want %q", last, want)
	}
}
