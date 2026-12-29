package middleware

import (
	"net/http"
	"strings"
)

// RejectDotSegments returns middleware that answers 400 to paths with a "." or
// ".." segment, also when it is percent-encoded. The upstream services resolve
// such segments, so /api/users/%2e%2e/auth/login would run the login endpoint
// while the gateway applies the rules of /api/users.
func RejectDotSegments() func(http.Handler) http.Handler {
	return func(next http.Handler) http.Handler {
		return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			segments := strings.FieldsFunc(r.URL.Path, func(c rune) bool { return c == '/' || c == '\\' })
			for _, segment := range segments {
				if segment == "." || segment == ".." {
					WriteErrorResponse(w, http.StatusBadRequest, "path must not contain dot segments")
					return
				}
			}
			next.ServeHTTP(w, r)
		})
	}
}
