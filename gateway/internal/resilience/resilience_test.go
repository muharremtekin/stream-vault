package resilience

import (
	"errors"
	"testing"
	"time"

	"github.com/streamvault/gateway/internal/config"
)

func newTestResilience(failureThreshold, successThreshold uint32, openTimeout time.Duration) *Resilience {
	return New(config.ResilienceConfig{
		CircuitBreaker: config.CBConfig{
			FailureThreshold: failureThreshold,
			SuccessThreshold: successThreshold,
			Timeout:          openTimeout,
		},
	}, []string{"test-service"})
}

func returning(err error) func() error {
	return func() error { return err }
}

func TestExecute_WhenClientsAbortBetweenFailures_StillOpensBreaker(t *testing.T) {
	res := newTestResilience(2, 1, time.Minute)
	upstreamErr := errors.New("upstream failed")

	for _, err := range []error{upstreamErr, ErrClientAborted, upstreamErr} {
		if got := res.Execute("test-service", returning(err)); !errors.Is(got, err) {
			t.Fatalf("Execute error = %v, want %v", got, err)
		}
	}

	if err := res.Execute("test-service", returning(nil)); !IsCircuitError(err) {
		t.Errorf("Execute error = %v, want an open circuit breaker", err)
	}
}

func TestExecute_WhenClientAbortsInHalfOpen_NeedsRealSuccess(t *testing.T) {
	res := newTestResilience(1, 1, time.Millisecond)
	upstreamErr := errors.New("upstream failed")

	_ = res.Execute("test-service", returning(upstreamErr))
	for deadline := time.Now().Add(time.Second); ; {
		err := res.Execute("test-service", returning(ErrClientAborted))
		if errors.Is(err, ErrClientAborted) {
			break
		}
		if time.Now().After(deadline) {
			t.Fatalf("circuit breaker did not become half-open: %v", err)
		}
	}

	if state := res.breakers["test-service"].State().String(); state != "half-open" {
		t.Errorf("state = %s after a client abort, want half-open", state)
	}
	if err := res.Execute("test-service", returning(nil)); err != nil {
		t.Fatalf("Execute error = %v, want nil", err)
	}
	if state := res.breakers["test-service"].State().String(); state != "closed" {
		t.Errorf("state = %s after a success, want closed", state)
	}
}
