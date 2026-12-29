package middleware

import (
	"context"
	"fmt"
	"math"
	"net"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/redis/go-redis/v9"
	"github.com/rs/zerolog/log"

	"github.com/streamvault/gateway/internal/metrics"
)

// RateLimiter holds the Redis client and rate limit parameters for the
// token bucket algorithm.
type RateLimiter struct {
	client            *redis.Client
	requestsPerSecond float64
	burst             int

	// Second, stricter bucket for the credential endpoints. Off while zero.
	authRequestsPerSecond float64
	authBurst             int
}

// tokenBucketScript is a Lua script executed atomically in Redis.
// It implements a token bucket: tokens are replenished at a fixed rate up to
// a maximum burst size. Each request consumes one token.
var tokenBucketScript = redis.NewScript(`
local key = KEYS[1]
local rate = tonumber(ARGV[1])
local burst = tonumber(ARGV[2])
local now = tonumber(ARGV[3])

local bucket = redis.call("HMGET", key, "tokens", "last")
local tokens = tonumber(bucket[1])
local last = tonumber(bucket[2])

if tokens == nil then
    tokens = burst
    last = now
end

local elapsed = math.max(0, now - last)
tokens = math.min(burst, tokens + elapsed * rate)

local allowed = 0
if tokens >= 1 then
    tokens = tokens - 1
    allowed = 1
end

redis.call("HMSET", key, "tokens", tokens, "last", now)
redis.call("EXPIRE", key, math.ceil(burst / rate) + 1)

return allowed
`)

// NewRateLimiter creates a RateLimiter backed by Redis.
func NewRateLimiter(redisURL string, requestsPerSecond float64, burst int) (*RateLimiter, error) {
	opts, err := redis.ParseURL(redisURL)
	if err != nil {
		return nil, fmt.Errorf("parsing redis url: %w", err)
	}

	client := redis.NewClient(opts)

	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()

	if err := client.Ping(ctx).Err(); err != nil {
		return nil, fmt.Errorf("connecting to redis: %w", err)
	}

	return &RateLimiter{
		client:            client,
		requestsPerSecond: requestsPerSecond,
		burst:             burst,
	}, nil
}

// SetAuthLimit adds a second bucket per client IP for the endpoints under
// /api/auth/ that accept credentials, on top of the general limit.
func (rl *RateLimiter) SetAuthLimit(requestsPerSecond float64, burst int) {
	rl.authRequestsPerSecond = requestsPerSecond
	rl.authBurst = burst
}

// Close shuts down the underlying Redis connection.
func (rl *RateLimiter) Close() error {
	return rl.client.Close()
}

// Ping checks if the underlying Redis connection is alive.
func (rl *RateLimiter) Ping(ctx context.Context) error {
	return rl.client.Ping(ctx).Err()
}

// Middleware returns an http middleware that enforces the token bucket rate
// limits per client IP. When a limit is exceeded it responds with 429.
func (rl *RateLimiter) Middleware() func(http.Handler) http.Handler {
	return func(next http.Handler) http.Handler {
		return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			clientIP := extractClientIP(r)

			if !rl.allow(r.Context(), "ratelimit:"+clientIP, rl.requestsPerSecond, rl.burst) {
				rejectRateLimited(w, clientIP, rl.requestsPerSecond)
				return
			}
			if rl.authBurst > 0 && acceptsCredentials(r) &&
				!rl.allow(r.Context(), "ratelimit:auth:"+clientIP, rl.authRequestsPerSecond, rl.authBurst) {
				rejectRateLimited(w, clientIP, rl.authRequestsPerSecond)
				return
			}

			next.ServeHTTP(w, r)
		})
	}
}

// allow takes one token from the bucket and reports whether there was one.
func (rl *RateLimiter) allow(ctx context.Context, key string, requestsPerSecond float64, burst int) bool {
	now := float64(time.Now().UnixMicro()) / 1e6

	allowed, err := tokenBucketScript.Run(ctx, rl.client, []string{key}, requestsPerSecond, burst, now).Int()
	if err != nil {
		log.Error().Err(err).Str("key", key).Msg("rate limiter script error")
		// Fail open: allow the request if Redis is unavailable.
		return true
	}
	return allowed != 0
}

// rejectRateLimited answers 429 and tells the client when the next token is due.
func rejectRateLimited(w http.ResponseWriter, clientIP string, requestsPerSecond float64) {
	metrics.GatewayRateLimitHitsTotal.Inc()
	log.Warn().Str("client_ip", clientIP).Msg("rate limit exceeded")
	w.Header().Set("Retry-After", strconv.Itoa(int(math.Ceil(1/requestsPerSecond))))
	WriteErrorResponse(w, http.StatusTooManyRequests, "rate limit exceeded, try again later")
}

// acceptsCredentials reports whether the request can be used to guess a
// password or a token. It covers the whole prefix instead of naming the
// endpoints, because the user service also accepts other spellings of them
// (/api/auth/Login). Logout is left out, so that it always works.
func acceptsCredentials(r *http.Request) bool {
	return r.Method == http.MethodPost &&
		strings.HasPrefix(r.URL.Path, "/api/auth/") &&
		r.URL.Path != "/api/auth/logout"
}

// extractClientIP returns the address of the connection. No trusted proxy
// runs in front of the gateway, so X-Forwarded-For and X-Real-IP only carry
// what the client wrote there.
func extractClientIP(r *http.Request) string {
	host, _, err := net.SplitHostPort(r.RemoteAddr)
	if err != nil {
		return r.RemoteAddr
	}
	return host
}

// NewNoOpRateLimiter returns a middleware that performs no rate limiting.
// Useful when Redis is not available during development.
func NewNoOpRateLimiter() func(http.Handler) http.Handler {
	return func(next http.Handler) http.Handler {
		return next
	}
}
