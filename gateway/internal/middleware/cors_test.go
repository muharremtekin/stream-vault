package middleware

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

const testOrigin = "http://localhost:3001"

func TestCORS_NoOriginHeader_PassesThrough(t *testing.T) {
	called := false
	handler := CORS(DefaultCORSOptions([]string{testOrigin}))(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/test", nil)
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called")
	}
	if rec.Header().Get("Access-Control-Allow-Origin") != "" {
		t.Error("expected no Access-Control-Allow-Origin header when no Origin sent")
	}
}

func TestCORS_UnknownOrigin_OmitsAllowOriginHeader(t *testing.T) {
	handler := CORS(DefaultCORSOptions([]string{testOrigin}))(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	for _, method := range []string{http.MethodGet, http.MethodOptions} {
		req := httptest.NewRequest(method, "/test", nil)
		req.Header.Set("Origin", "http://evil.com")
		rec := httptest.NewRecorder()

		handler.ServeHTTP(rec, req)

		if acao := rec.Header().Get("Access-Control-Allow-Origin"); acao != "" {
			t.Errorf("%s: expected no Access-Control-Allow-Origin, got %q", method, acao)
		}
	}
}

func TestCORS_SpecificOriginAllowed_EchosOrigin(t *testing.T) {
	opts := CORSOptions{
		AllowedOrigins: []string{"http://app.com"},
		AllowedMethods: []string{"GET"},
		AllowedHeaders: []string{"Content-Type"},
		MaxAge:         600,
	}
	handler := CORS(opts)(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/test", nil)
	req.Header.Set("Origin", "http://app.com")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	acao := rec.Header().Get("Access-Control-Allow-Origin")
	if acao != "http://app.com" {
		t.Errorf("expected origin 'http://app.com', got %q", acao)
	}
	vary := rec.Header().Get("Vary")
	if vary != "Origin" {
		t.Errorf("expected Vary 'Origin', got %q", vary)
	}
}

func TestCORS_SpecificOriginDenied_NoHeaders(t *testing.T) {
	opts := CORSOptions{
		AllowedOrigins: []string{"http://app.com"},
		AllowedMethods: []string{"GET"},
		AllowedHeaders: []string{"Content-Type"},
		MaxAge:         600,
	}
	called := false
	handler := CORS(opts)(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		called = true
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/test", nil)
	req.Header.Set("Origin", "http://evil.com")
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if !called {
		t.Error("expected next handler to be called even for disallowed origin")
	}
	if rec.Header().Get("Access-Control-Allow-Origin") != "" {
		t.Error("expected no Access-Control-Allow-Origin for disallowed origin")
	}
}

func TestCORS_PreflightOptions_Returns204(t *testing.T) {
	handler := CORS(DefaultCORSOptions([]string{testOrigin}))(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("next handler should not be called for preflight")
	}))

	req := httptest.NewRequest(http.MethodOptions, "/test", nil)
	req.Header.Set("Origin", testOrigin)
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	if rec.Code != http.StatusNoContent {
		t.Errorf("expected 204, got %d", rec.Code)
	}
	if rec.Header().Get("Access-Control-Allow-Methods") == "" {
		t.Error("expected Access-Control-Allow-Methods header on preflight")
	}
	allowedHeaders := rec.Header().Get("Access-Control-Allow-Headers")
	for _, name := range []string{"Authorization", "Content-Type", "X-Profile-Id", "Idempotency-Key"} {
		if !strings.Contains(allowedHeaders, name) {
			t.Errorf("expected %s in Access-Control-Allow-Headers, got %q", name, allowedHeaders)
		}
	}
	if rec.Header().Get("Access-Control-Max-Age") == "" {
		t.Error("expected Access-Control-Max-Age header on preflight")
	}
}

func TestCORS_Credentials_EchosOriginNotStar(t *testing.T) {
	opts := DefaultCORSOptions([]string{testOrigin})
	opts.AllowCredentials = true
	handler := CORS(opts)(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/test", nil)
	req.Header.Set("Origin", testOrigin)
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	acao := rec.Header().Get("Access-Control-Allow-Origin")
	if acao == "*" {
		t.Error("expected specific origin, not wildcard, when credentials are enabled")
	}
	if acao != testOrigin {
		t.Errorf("expected origin %q, got %q", testOrigin, acao)
	}
	creds := rec.Header().Get("Access-Control-Allow-Credentials")
	if creds != "true" {
		t.Errorf("expected Access-Control-Allow-Credentials 'true', got %q", creds)
	}
}

func TestCORS_ExposedHeaders_Set(t *testing.T) {
	handler := CORS(DefaultCORSOptions([]string{testOrigin}))(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))

	req := httptest.NewRequest(http.MethodGet, "/test", nil)
	req.Header.Set("Origin", testOrigin)
	rec := httptest.NewRecorder()

	handler.ServeHTTP(rec, req)

	exposed := rec.Header().Get("Access-Control-Expose-Headers")
	if exposed == "" {
		t.Error("expected Access-Control-Expose-Headers to be set")
	}
}
