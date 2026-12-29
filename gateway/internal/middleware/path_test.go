package middleware

import (
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestRejectDotSegments(t *testing.T) {
	tests := []struct {
		name   string
		target string
		want   int
	}{
		{"encoded parent reaches the login endpoint", "/api/users/%2e%2e/auth/login", http.StatusBadRequest},
		{"upper case encoding", "/api/users/%2E%2E/auth/login", http.StatusBadRequest},
		{"half encoded", "/api/users/.%2e/auth/login", http.StatusBadRequest},
		{"encoded slashes", "/api/users%2f..%2fauth/login", http.StatusBadRequest},
		{"encoded backslashes", "/api/users%5c..%5cauth/login", http.StatusBadRequest},
		{"plain parent", "/api/users/../auth/login", http.StatusBadRequest},
		{"current directory", "/api/%2e/users", http.StatusBadRequest},
		{"parent at the end", "/api/users/%2e%2e", http.StatusBadRequest},
		{"normal path", "/api/auth/login", http.StatusOK},
		{"dots inside a name", "/stream/abc/720p/seg..001.ts", http.StatusOK},
		{"dots in the query", "/api/search?q=../x", http.StatusOK},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			handler := RejectDotSegments()(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
				w.WriteHeader(http.StatusOK)
			}))
			rec := httptest.NewRecorder()

			handler.ServeHTTP(rec, httptest.NewRequest(http.MethodPost, tt.target, nil))

			if rec.Code != tt.want {
				t.Errorf("status = %d, want %d", rec.Code, tt.want)
			}
		})
	}
}
