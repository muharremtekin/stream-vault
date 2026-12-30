package middleware

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestSubscription_FreeRole_Returns403(t *testing.T) {
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called for Free role")
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "Free")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusForbidden {
		t.Errorf("expected 403, got %d", rec.Code)
	}

	var body struct {
		Message string `json:"message"`
	}
	if err := json.NewDecoder(rec.Body).Decode(&body); err != nil {
		t.Fatalf("failed to decode body: %v", err)
	}
	if body.Message != "subscription required for streaming" {
		t.Errorf("unexpected message: %q", body.Message)
	}
}

func TestSubscription_ProtoFreeRole_Returns403(t *testing.T) {
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called for SUBSCRIPTION_TIER_FREE role")
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "SUBSCRIPTION_TIER_FREE")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusForbidden {
		t.Errorf("expected 403, got %d", rec.Code)
	}
}

func TestSubscription_EmptyRole_DefaultsToFree_Returns403(t *testing.T) {
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called for empty role (defaults to Free)")
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	// No X-User-Role header set
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusForbidden {
		t.Errorf("expected 403, got %d", rec.Code)
	}
}

func TestSubscription_BasicRole_Passes(t *testing.T) {
	called := false
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "Basic")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for Basic role")
	}
	if rec.Code != http.StatusOK {
		t.Errorf("expected 200, got %d", rec.Code)
	}
}

func TestSubscription_StandardRole_Passes(t *testing.T) {
	called := false
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "Standard")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for Standard role")
	}
}

func TestSubscription_PremiumRole_Passes(t *testing.T) {
	called := false
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "Premium")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for Premium role")
	}
}

// The quality comes from the route, so these tests go through a real mux.
func TestSubscription_RequestedQuality(t *testing.T) {
	tests := []struct {
		name string
		role string
		path string
		want int
	}{
		{"BasicUserRequests4k_Returns403", "Basic", "/stream/movie-1/4k/playlist.m3u8", http.StatusForbidden},
		{"BasicUserRequests4kSegment_Returns403", "Basic", "/stream/movie-1/4k/segment_000.ts", http.StatusForbidden},
		{"BasicUserRequests1080p_Returns403", "Basic", "/stream/movie-1/1080p/playlist.m3u8", http.StatusForbidden},
		{"BasicUserRequests720p_Passes", "Basic", "/stream/movie-1/720p/playlist.m3u8", http.StatusOK},
		{"StandardUserRequests1080p_Passes", "Standard", "/stream/movie-1/1080p/segment_000.ts", http.StatusOK},
		{"StandardUserRequests4k_Returns403", "Standard", "/stream/movie-1/4k/segment_000.ts", http.StatusForbidden},
		{"PremiumUserRequests4k_Passes", "Premium", "/stream/movie-1/4k/playlist.m3u8", http.StatusOK},
		{"AdminRequests4k_Passes", "Admin", "/stream/movie-1/4k/playlist.m3u8", http.StatusOK},
		{"UnknownQuality_Returns403", "Premium", "/stream/movie-1/8k/playlist.m3u8", http.StatusForbidden},
		{"EncodedSlashIn720pSegment_Returns403", "Basic", "/stream/movie-1/720p/..%2F4k%2Fsegment_000.ts", http.StatusForbidden},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			next := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				w.WriteHeader(http.StatusOK)
			}))
			mux := http.NewServeMux()
			mux.Handle("GET /stream/{contentId}/{quality}/playlist.m3u8", next)
			mux.Handle("GET /stream/{contentId}/{quality}/{segment}", next)

			req := httptest.NewRequest(http.MethodGet, tt.path, nil)
			req.Header.Set("X-User-Role", tt.role)
			rec := httptest.NewRecorder()

			mux.ServeHTTP(rec, req)

			if rec.Code != tt.want {
				t.Errorf("GET %s as %s: expected %d, got %d", tt.path, tt.role, tt.want, rec.Code)
			}
		})
	}
}

func TestSubscription_AdminRole_Passes(t *testing.T) {
	called := false
	handler := Subscription()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/movie-1/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "Admin")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for Admin role")
	}
}
