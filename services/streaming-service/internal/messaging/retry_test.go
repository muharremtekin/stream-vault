package messaging

import (
	"context"
	"errors"
	"testing"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
)

// settlement records how a message was settled.
type settlement struct{ acks, requeues, deadLetters int }

func (s *settlement) Ack(uint64, bool) error { s.acks++; return nil }
func (s *settlement) Nack(_ uint64, _ bool, requeue bool) error {
	if requeue {
		s.requeues++
	} else {
		s.deadLetters++
	}
	return nil
}
func (s *settlement) Reject(tag uint64, requeue bool) error { return s.Nack(tag, false, requeue) }

func TestRetry_WhenAlwaysFailing_StopsAfterLimit(t *testing.T) {
	var got settlement
	calls := 0

	ok := retryOrDeadLetter(context.Background(), amqp.Delivery{Acknowledger: &got},
		[]time.Duration{time.Millisecond, time.Millisecond},
		func() error { calls++; return errors.New("still down") })

	if ok || calls != 3 {
		t.Fatalf("ok = %v, calls = %d, want false and 3", ok, calls)
	}
	if want := (settlement{deadLetters: 1}); got != want {
		t.Fatalf("settlement = %+v, want %+v", got, want)
	}
}

func TestRetry_WhenSecondAttemptSucceeds_LeavesTheAckToTheCaller(t *testing.T) {
	var got settlement
	calls := 0

	ok := retryOrDeadLetter(context.Background(), amqp.Delivery{Acknowledger: &got},
		[]time.Duration{time.Millisecond, time.Millisecond},
		func() error {
			calls++
			if calls == 1 {
				return errors.New("down for a moment")
			}
			return nil
		})

	if !ok || calls != 2 || got != (settlement{}) {
		t.Fatalf("ok = %v, calls = %d, settlement = %+v", ok, calls, got)
	}
}

func TestRetry_WhenServiceStops_DoesNotSettle(t *testing.T) {
	var got settlement
	ctx, cancel := context.WithCancel(context.Background())

	ok := retryOrDeadLetter(ctx, amqp.Delivery{Acknowledger: &got},
		[]time.Duration{time.Hour},
		func() error { cancel(); return ctx.Err() })

	if ok || got != (settlement{}) {
		t.Fatalf("ok = %v, settlement = %+v, want false and nothing settled", ok, got)
	}
}
