package middleware

import (
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"testing"

	"github.com/alicebob/miniredis/v2"
)

func TestExtractClientIP_RemoteAddr(t *testing.T) {
	req := httptest.NewRequest(http.MethodGet, "/", nil)
	req.RemoteAddr = "192.168.1.1:12345"

	ip := extractClientIP(req)
	if ip != "192.168.1.1" {
		t.Errorf("expected '192.168.1.1', got %q", ip)
	}
}

func TestRateLimiter_AllowsWithinBurst(t *testing.T) {
	mr := miniredis.RunT(t)

	rl, err := NewRateLimiter("redis://"+mr.Addr(), 10.0, 5)
	if err != nil {
		t.Fatalf("failed to create rate limiter: %v", err)
	}
	defer rl.Close()

	handler := rl.Middleware()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	for i := 0; i < 5; i++ {
		req := httptest.NewRequest(http.MethodGet, "/test", nil)
		req.RemoteAddr = "10.0.0.1:1234"
		rec := httptest.NewRecorder()

		handler.ServeHTTP(rec, req)

		if rec.Code != http.StatusOK {
			t.Errorf("request %d: expected 200, got %d", i+1, rec.Code)
		}
	}
}

func TestRateLimiter_BlocksAfterBurstExceeded(t *testing.T) {
	mr := miniredis.RunT(t)

	rl, err := NewRateLimiter("redis://"+mr.Addr(), 1.0, 2)
	if err != nil {
		t.Fatalf("failed to create rate limiter: %v", err)
	}
	defer rl.Close()

	handler := rl.Middleware()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	// First 2 requests should pass (burst = 2)
	for i := 0; i < 2; i++ {
		req := httptest.NewRequest(http.MethodGet, "/test", nil)
		req.RemoteAddr = "10.0.0.2:1234"
		rec := httptest.NewRecorder()

		handler.ServeHTTP(rec, req)

		if rec.Code != http.StatusOK {
			t.Errorf("request %d: expected 200, got %d", i+1, rec.Code)
		}
	}

	// 3rd request should be blocked
	req := httptest.NewRequest(http.MethodGet, "/test", nil)
	req.RemoteAddr = "10.0.0.2:1234"
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusTooManyRequests {
		t.Errorf("expected 429, got %d", rec.Code)
	}
	if ra := rec.Header().Get("Retry-After"); ra != "1" {
		t.Errorf("expected Retry-After '1', got %q", ra)
	}

	var body ErrorResponse
	if err := json.NewDecoder(rec.Body).Decode(&body); err != nil {
		t.Fatalf("failed to decode body: %v", err)
	}
	if body.Status != 429 {
		t.Errorf("expected body status 429, got %d", body.Status)
	}
}

func TestNoOpRateLimiter_AlwaysAllows(t *testing.T) {
	handler := NewNoOpRateLimiter()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	for i := 0; i < 100; i++ {
		req := httptest.NewRequest(http.MethodGet, "/test", nil)
		rec := httptest.NewRecorder()

		handler.ServeHTTP(rec, req)

		if rec.Code != http.StatusOK {
			t.Errorf("request %d: expected 200, got %d", i+1, rec.Code)
		}
	}
}

func TestMiddleware_WithRotatingForwardedFor_StillLimits(t *testing.T) {
	mr := miniredis.RunT(t)

	rl, err := NewRateLimiter("redis://"+mr.Addr(), 1.0, 2)
	if err != nil {
		t.Fatalf("failed to create rate limiter: %v", err)
	}
	defer rl.Close()

	handler := rl.Middleware()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	want := []int{http.StatusOK, http.StatusOK, http.StatusTooManyRequests}
	for i, status := range want {
		req := httptest.NewRequest(http.MethodGet, "/test", nil)
		req.RemoteAddr = "10.0.0.3:1234"
		req.Header.Set("X-Forwarded-For", fmt.Sprintf("1.2.3.%d", i))
		req.Header.Set("X-Real-IP", fmt.Sprintf("1.2.4.%d", i))
		rec := httptest.NewRecorder()

		handler.ServeHTTP(rec, req)

		if rec.Code != status {
			t.Errorf("request %d: expected %d, got %d", i+1, status, rec.Code)
		}
	}
}

func TestMiddleware_LoginOverBurst_Returns429(t *testing.T) {
	mr := miniredis.RunT(t)

	rl, err := NewRateLimiter("redis://"+mr.Addr(), 100.0, 200)
	if err != nil {
		t.Fatalf("failed to create rate limiter: %v", err)
	}
	defer rl.Close()
	rl.SetAuthLimit(0.2, 3)

	handler := rl.Middleware()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))
	send := func(method, path string) *httptest.ResponseRecorder {
		req := httptest.NewRequest(method, path, nil)
		req.RemoteAddr = "10.0.0.4:1234"
		rec := httptest.NewRecorder()
		handler.ServeHTTP(rec, req)
		return rec
	}

	// Every credential endpoint shares one bucket.
	for _, path := range []string{"/api/auth/login", "/api/auth/register", "/api/auth/refresh"} {
		if rec := send(http.MethodPost, path); rec.Code != http.StatusOK {
			t.Errorf("POST %s: expected 200, got %d", path, rec.Code)
		}
	}

	// ASP.NET ignores case and a trailing slash, so neither may escape the limit.
	for _, path := range []string{"/api/auth/login", "/api/auth/Login", "/api/auth/login/"} {
		rec := send(http.MethodPost, path)
		if rec.Code != http.StatusTooManyRequests {
			t.Errorf("POST %s: expected 429, got %d", path, rec.Code)
		}
		if ra := rec.Header().Get("Retry-After"); ra != "5" {
			t.Errorf("POST %s: expected Retry-After '5', got %q", path, ra)
		}
	}

	// Logging out must stay possible, and other routes keep their own limit.
	if rec := send(http.MethodPost, "/api/auth/logout"); rec.Code != http.StatusOK {
		t.Errorf("POST /api/auth/logout: expected 200, got %d", rec.Code)
	}
	if rec := send(http.MethodGet, "/api/catalog/movies"); rec.Code != http.StatusOK {
		t.Errorf("GET /api/catalog/movies: expected 200, got %d", rec.Code)
	}
}
