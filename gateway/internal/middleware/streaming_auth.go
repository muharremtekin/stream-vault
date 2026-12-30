package middleware

import (
	"net/http"
	"strings"
)

// adminPrefixes lists URL path prefixes that require the Admin role.
var adminPrefixes = []string{
	"/api/stream/upload",
	"/api/encoding/",
}

// StreamingAuth returns middleware that enforces Admin role checks on
// privileged routes: video upload, encoding job management and catalog writes.
// It must run after Auth, which sets the role from the token.
func StreamingAuth() func(http.Handler) http.Handler {
	return func(next http.Handler) http.Handler {
		return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			if requiresAdmin(r.Method, r.URL.Path) {
				role := r.Header.Get("X-User-Role")
				if role != "Admin" {
					WriteErrorResponse(w, http.StatusForbidden, "admin access required")
					return
				}
			}

			next.ServeHTTP(w, r)
		})
	}
}

// requiresAdmin checks whether the request is limited to the Admin role.
func requiresAdmin(method, path string) bool {
	if hasAnyPrefix(path, adminPrefixes) {
		return true
	}
	if !strings.HasPrefix(path, "/api/catalog") {
		return false
	}
	switch method {
	case http.MethodGet, http.MethodHead, http.MethodOptions:
		return false
	default:
		return true
	}
}
