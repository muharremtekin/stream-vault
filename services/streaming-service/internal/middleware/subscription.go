package middleware

import (
	"net/http"
	"strings"

	"github.com/streamvault/streaming-service/internal/handler"
	"github.com/streamvault/streaming-service/internal/hls"
)

// Subscription refuses users without a plan and, on routes that name a quality,
// users whose plan does not include it.
func Subscription() func(http.Handler) http.Handler {
	return func(next http.Handler) http.Handler {
		return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			role := r.Header.Get("X-User-Role")
			if role == "" {
				role = "Free"
			}

			// Admin has full streaming access
			if role == "Admin" {
				next.ServeHTTP(w, r)
				return
			}

			if role == "Free" || role == "SUBSCRIPTION_TIER_FREE" {
				handler.WriteErrorResponse(w, http.StatusForbidden, "subscription required for streaming")
				return
			}

			if quality := r.PathValue("quality"); quality != "" {
				// An encoded slash in the segment name could point the storage
				// key at the directory of another quality.
				escapes := strings.Contains(r.PathValue("segment"), "/")
				if escapes || !hls.IsAllowed(role, quality) {
					handler.WriteErrorResponse(w, http.StatusForbidden, "quality not available for your subscription tier")
					return
				}
			}

			next.ServeHTTP(w, r)
		})
	}
}
