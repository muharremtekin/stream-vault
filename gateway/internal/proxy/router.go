package proxy

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"net/http/httputil"
	"strings"
	"time"

	"github.com/rs/zerolog/log"
	"github.com/streamvault/gateway/internal/discovery"
	"github.com/streamvault/gateway/internal/metrics"
	"github.com/streamvault/gateway/internal/middleware"
	"github.com/streamvault/gateway/internal/resilience"
)

// Route maps a URL path prefix to an upstream service.
type Route struct {
	// PathPrefix is the URL prefix that triggers this route (e.g. "/api/auth").
	PathPrefix string
	// ServiceName is the logical service name resolved through discovery.
	ServiceName string
	// StripPrefix controls whether PathPrefix is stripped before proxying.
	StripPrefix bool
	// Streaming enables a streaming-optimised reverse proxy that flushes
	// response bytes immediately instead of buffering (FlushInterval: -1).
	Streaming bool
	// Upload replaces the per-service timeout with the longer upload timeout
	// and keeps the route out of the circuit breaker.
	Upload bool
}

// DefaultRoutes returns the standard set of gateway routes that map public
// API paths to internal micro-services.
func DefaultRoutes() []Route {
	return []Route{
		{
			PathPrefix:  "/api/auth",
			ServiceName: "user-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/users",
			ServiceName: "user-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/profile",
			ServiceName: "user-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/watchlist",
			ServiceName: "user-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/catalog",
			ServiceName: "catalog-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/stream",
			ServiceName: "streaming-service",
			StripPrefix: false,
			Streaming:   true,
		},
		{
			PathPrefix:  "/api/stream/upload",
			ServiceName: "streaming-service",
			StripPrefix: false,
			Streaming:   true,
			Upload:      true,
		},
		{
			PathPrefix:  "/stream",
			ServiceName: "streaming-service",
			StripPrefix: false,
			Streaming:   true,
		},
		{
			PathPrefix:  "/api/encoding",
			ServiceName: "encoding-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/search",
			ServiceName: "search-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/recommendations",
			ServiceName: "recommendation-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/plans",
			ServiceName: "subscription-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/subscriptions",
			ServiceName: "subscription-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/api/notifications",
			ServiceName: "notification-service",
			StripPrefix: false,
		},
		{
			PathPrefix:  "/ws/notifications",
			ServiceName: "notification-service",
			StripPrefix: false,
			Streaming:   true,
		},
	}
}

// Router holds the route table and builds an http.ServeMux that forwards
// requests to the appropriate upstream service.
type Router struct {
	routes        []Route
	resolver      *discovery.Resolver
	manager       *UpstreamManager
	resilience    *resilience.Resilience
	uploadTimeout time.Duration
}

// NewRouter creates a Router with the given routes, discovery resolver,
// upstream connection manager, resilience patterns, and the time limit for
// upload routes. If res is nil, requests are proxied without circuit breaker,
// bulkhead, or timeout.
func NewRouter(routes []Route, resolver *discovery.Resolver, manager *UpstreamManager, res *resilience.Resilience, uploadTimeout time.Duration) *Router {
	return &Router{
		routes:        routes,
		resolver:      resolver,
		manager:       manager,
		resilience:    res,
		uploadTimeout: uploadTimeout,
	}
}

// Handler builds an http.Handler that matches incoming requests against the
// route table and proxies them to the resolved upstream address. Unmatched
// paths receive a 404 response.
func (rt *Router) Handler() http.Handler {
	mux := http.NewServeMux()

	for _, route := range rt.routes {
		r := route // capture loop variable

		var handler http.HandlerFunc
		if rt.resilience != nil {
			handler = rt.resilientHandler(r)
		} else {
			handler = rt.plainHandler(r)
		}

		// Wrap the handler so that WebSocket upgrade requests bypass
		// resilience patterns (timeouts, circuit breakers, bulkheads)
		// which are incompatible with long-lived connections.
		wrapped := rt.withWebSocketBypass(r, handler)

		// Register both with and without trailing slash to avoid 301 redirects.
		mux.Handle(r.PathPrefix+"/", wrapped)
		mux.Handle(r.PathPrefix, wrapped)
	}

	return mux
}

// isWebSocketUpgrade reports whether the request is a WebSocket upgrade.
func isWebSocketUpgrade(r *http.Request) bool {
	return strings.EqualFold(r.Header.Get("Upgrade"), "websocket")
}

// withWebSocketBypass returns a handler that detects WebSocket upgrade
// requests and proxies them directly (without resilience patterns) using
// a bare HTTP transport. Non-WebSocket requests are forwarded to the
// original handler unchanged.
func (rt *Router) withWebSocketBypass(route Route, next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, req *http.Request) {
		if !isWebSocketUpgrade(req) {
			next.ServeHTTP(w, req)
			return
		}

		addr, err := rt.resolver.Resolve(route.ServiceName)
		if err != nil {
			log.Error().Err(err).Str("service", route.ServiceName).Msg("service resolution failed for websocket")
			middleware.WriteErrorResponse(w, http.StatusBadGateway, "service unavailable")
			return
		}

		proxy, err := rt.manager.GetWebSocketProxy(addr, route.StripPrefix, route.PathPrefix)
		if err != nil {
			log.Error().Err(err).Str("address", addr).Msg("failed to create websocket proxy")
			middleware.WriteErrorResponse(w, http.StatusBadGateway, "bad gateway")
			return
		}

		log.Debug().
			Str("service", route.ServiceName).
			Str("upstream", addr).
			Str("path", req.URL.Path).
			Msg("proxying websocket upgrade")

		proxy.ServeHTTP(w, req)
	}
}

// plainHandler proxies requests without resilience patterns (backward compat).
func (rt *Router) plainHandler(r Route) http.HandlerFunc {
	return func(w http.ResponseWriter, req *http.Request) {
		addr, err := rt.resolver.Resolve(r.ServiceName)
		if err != nil {
			log.Error().Err(err).Str("service", r.ServiceName).Msg("service resolution failed")
			middleware.WriteErrorResponse(w, http.StatusBadGateway, "service unavailable")
			return
		}

		proxy, err := rt.getProxy(r, addr)
		if err != nil {
			log.Error().Err(err).Str("address", addr).Msg("failed to create reverse proxy")
			middleware.WriteErrorResponse(w, http.StatusBadGateway, "bad gateway")
			return
		}

		proxy.ServeHTTP(w, req)
	}
}

// resilientHandler wraps the proxy call with bulkhead → timeout → circuit breaker.
// Upload routes only get the bulkhead and the upload timeout.
func (rt *Router) resilientHandler(r Route) http.HandlerFunc {
	return func(w http.ResponseWriter, req *http.Request) {
		svc := r.ServiceName

		// 1. Bulkhead: fast-fail if service concurrency limit reached.
		if !rt.resilience.AcquireBulkhead(svc, req.Context()) {
			log.Warn().Str("service", svc).Msg("bulkhead full, rejecting request")
			middleware.WriteErrorResponse(w, http.StatusServiceUnavailable, "service overloaded")
			return
		}
		defer rt.resilience.ReleaseBulkhead(svc)

		if r.Upload {
			extendDeadlines(w, rt.uploadTimeout)
			// The read deadline ends with the request body. Without this limit a
			// silent upstream would keep the bulkhead slot.
			ctx, cancel := context.WithTimeout(req.Context(), rt.uploadTimeout)
			defer cancel()
			rt.plainHandler(r)(w, req.WithContext(ctx))
			return
		}

		// 2. Timeout: set per-service context deadline.
		timeout := rt.resilience.GetTimeout(svc)
		ctx, cancel := context.WithTimeout(req.Context(), timeout)
		defer cancel()
		req = req.WithContext(ctx)

		// 3. Resolve outside the circuit breaker. An open breaker would keep the
		// service away for up to 30s after Consul lists it again.
		addr, resolveErr := rt.resolver.Resolve(svc)
		if resolveErr != nil {
			log.Error().Err(resolveErr).Str("service", svc).Msg("service resolution failed")
			if !resilience.ServeFallback(w, req, svc) {
				middleware.WriteErrorResponse(w, http.StatusBadGateway, "service unavailable")
			}
			return
		}

		// 4. Circuit breaker: wraps the proxy call.
		aborted := false
		err := rt.resilience.Execute(svc, func() error {
			proxy, proxyErr := rt.getProxy(r, addr)
			if proxyErr != nil {
				log.Error().Err(proxyErr).Str("address", addr).Msg("failed to create reverse proxy")
				middleware.WriteErrorResponse(w, http.StatusBadGateway, "bad gateway")
				return fmt.Errorf("proxy %s: %w", addr, proxyErr)
			}

			sc := &resilience.StatusCapture{ResponseWriter: w, Code: http.StatusOK}
			aborted = serveProxy(proxy, sc, req)

			if errors.Is(req.Context().Err(), context.Canceled) {
				return resilience.ErrClientAborted
			}
			if aborted {
				return fmt.Errorf("response from %s was cut short", svc)
			}
			if sc.Code >= 500 {
				return fmt.Errorf("upstream %s returned %d", svc, sc.Code)
			}
			return nil
		})

		if err != nil {
			if resilience.IsCircuitError(err) {
				log.Warn().Str("service", svc).Msg("circuit breaker open, fast-failing")
				// Try graceful degradation fallback before generic 503.
				if !resilience.ServeFallback(w, req, svc) {
					middleware.WriteErrorResponse(w, http.StatusServiceUnavailable, "service temporarily unavailable")
				}
				return
			}
			// Check if the error was a context timeout (deadline exceeded).
			if errors.Is(req.Context().Err(), context.DeadlineExceeded) {
				metrics.GatewayUpstreamTimeoutsTotal.WithLabelValues(svc).Inc()
			}
			// For non-circuit errors the response to the client is already written,
			// so we only log the failure.
			log.Debug().Err(err).Str("service", svc).Msg("upstream request failed")
		}

		// The server must drop the connection. Otherwise the client takes the
		// part it received for the whole response.
		if aborted {
			panic(http.ErrAbortHandler)
		}
	}
}

// serveProxy runs the proxy and reports whether it aborted the response with
// http.ErrAbortHandler. The circuit breaker would count that panic as a
// failure even when the client caused it. The caller must panic again.
func serveProxy(proxy http.Handler, w http.ResponseWriter, req *http.Request) (aborted bool) {
	defer func() {
		if rec := recover(); rec != nil {
			if rec != http.ErrAbortHandler {
				panic(rec)
			}
			aborted = true
		}
	}()

	proxy.ServeHTTP(w, req)
	return false
}

// extendDeadlines replaces the server's read and write timeouts for this
// request, because they are too short for a large upload.
func extendDeadlines(w http.ResponseWriter, timeout time.Duration) {
	deadline := time.Now().Add(timeout)
	controller := http.NewResponseController(w)
	if err := errors.Join(controller.SetReadDeadline(deadline), controller.SetWriteDeadline(deadline)); err != nil {
		log.Error().Err(err).Msg("failed to extend the upload deadlines, server timeouts apply")
	}
}

// getProxy returns the appropriate reverse proxy (streaming or regular).
func (rt *Router) getProxy(r Route, addr string) (*httputil.ReverseProxy, error) {
	if r.Streaming {
		return rt.manager.GetStreamingProxy(addr, r.StripPrefix, r.PathPrefix)
	}
	return rt.manager.GetProxy(addr, r.StripPrefix, r.PathPrefix)
}
