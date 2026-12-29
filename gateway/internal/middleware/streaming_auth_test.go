package middleware

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"
)

func TestRequiresAdmin(t *testing.T) {
	tests := []struct {
		method string
		path   string
		want   bool
	}{
		{http.MethodPost, "/api/stream/upload", true},
		{http.MethodPost, "/api/stream/upload/multipart", true},
		{http.MethodGet, "/api/encoding/jobs", true},
		{http.MethodGet, "/api/encoding/jobs/abc123", true},
		{http.MethodGet, "/api/stream/continue-watching", false},
		{http.MethodPost, "/api/stream/abc/progress", false},
		{http.MethodGet, "/stream/abc/manifest.m3u8", false},
		{http.MethodGet, "/api/catalog/movies", false},
		{http.MethodHead, "/api/catalog/movies", false},
		{http.MethodOptions, "/api/catalog/movies", false},
		{http.MethodPost, "/api/catalog/movies", true},
		{http.MethodPost, "/api/catalog/series/1/episodes", true},
		{http.MethodPut, "/api/catalog/movies/1", true},
		{http.MethodPatch, "/api/catalog/movies/1", true},
		{http.MethodDelete, "/api/catalog/movies/1", true},
		{http.MethodGet, "/health", false},
		{http.MethodGet, "/", false},
	}

	for _, tt := range tests {
		t.Run(tt.method+" "+tt.path, func(t *testing.T) {
			got := requiresAdmin(tt.method, tt.path)
			if got != tt.want {
				t.Errorf("requiresAdmin(%q, %q) = %v, want %v", tt.method, tt.path, got, tt.want)
			}
		})
	}
}

// The two middlewares run together because the role comes from the token.
func TestStreamingAuth_PostCatalogAsUser_Returns403(t *testing.T) {
	tests := []struct {
		role string
		want int
	}{
		{"Premium", http.StatusForbidden},
		{"Admin", http.StatusCreated},
	}

	for _, tt := range tests {
		t.Run(tt.role, func(t *testing.T) {
			next := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				w.WriteHeader(http.StatusCreated)
			})
			handler := Auth(testSecret, testIssuer)(StreamingAuth()(next))

			req := httptest.NewRequest(http.MethodPost, "/api/catalog/movies", nil)
			req.Header.Set("Authorization", "Bearer "+generateTestJWT(testSecret, testIssuer, "user-1", tt.role, time.Now().Add(time.Hour)))
			req.Header.Set("X-User-Role", "Admin")
			rec := httptest.NewRecorder()

			handler.ServeHTTP(rec, req)

			if rec.Code != tt.want {
				t.Errorf("expected %d, got %d", tt.want, rec.Code)
			}
		})
	}
}

func TestStreamingAuth_AdminPath_AdminRole_Passes(t *testing.T) {
	called := false
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodPost, "/api/stream/upload", nil)
	req.Header.Set("X-User-Role", "Admin")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for Admin role on admin path")
	}
	if rec.Code != http.StatusOK {
		t.Errorf("expected 200, got %d", rec.Code)
	}
}

func TestStreamingAuth_AdminPath_PremiumRole_Returns403(t *testing.T) {
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called for non-Admin on admin path")
	}))

	req := httptest.NewRequest(http.MethodPost, "/api/stream/upload", nil)
	req.Header.Set("X-User-Role", "Premium")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusForbidden {
		t.Errorf("expected 403, got %d", rec.Code)
	}

	var body ErrorResponse
	if err := json.NewDecoder(rec.Body).Decode(&body); err != nil {
		t.Fatalf("failed to decode body: %v", err)
	}
	if body.Message != "admin access required" {
		t.Errorf("unexpected message: %q", body.Message)
	}
}

func TestStreamingAuth_AdminPath_NoRole_Returns403(t *testing.T) {
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called without role header on admin path")
	}))

	req := httptest.NewRequest(http.MethodGet, "/api/encoding/jobs", nil)
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusForbidden {
		t.Errorf("expected 403, got %d", rec.Code)
	}
}

func TestStreamingAuth_AdminPath_FreeRole_Returns403(t *testing.T) {
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called for Free role on admin path")
	}))

	req := httptest.NewRequest(http.MethodPost, "/api/stream/upload", nil)
	req.Header.Set("X-User-Role", "Free")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusForbidden {
		t.Errorf("expected 403, got %d", rec.Code)
	}
}

func TestStreamingAuth_NonAdminPath_PremiumRole_Passes(t *testing.T) {
	called := false
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/api/stream/continue-watching", nil)
	req.Header.Set("X-User-Role", "Premium")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for non-admin path")
	}
	if rec.Code != http.StatusOK {
		t.Errorf("expected 200, got %d", rec.Code)
	}
}

func TestStreamingAuth_NonAdminPath_FreeRole_Passes(t *testing.T) {
	called := false
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/stream/abc/manifest.m3u8", nil)
	req.Header.Set("X-User-Role", "Free")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for non-admin path even with Free role")
	}
}

func TestStreamingAuth_EncodingPath_AdminRole_Passes(t *testing.T) {
	called := false
	handler := StreamingAuth()(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/api/encoding/jobs/abc123", nil)
	req.Header.Set("X-User-Role", "Admin")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called for Admin on encoding path")
	}
}
