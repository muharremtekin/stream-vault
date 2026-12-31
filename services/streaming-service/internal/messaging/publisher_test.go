package messaging

import (
	"context"
	"errors"
	"testing"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"

	"github.com/streamvault/streaming-service/internal/amqpconn"
	"github.com/streamvault/streaming-service/internal/config"
)

type brokerAnswer int

const (
	ack brokerAnswer = iota
	nack
	unroutable
	silence
)

// fakeChannel gives the next answer to each published message.
type fakeChannel struct {
	answers []brokerAnswer
	returns chan amqp.Return
}

func (c *fakeChannel) publish(_ context.Context, _, _ string, mandatory, _ bool, msg amqp.Publishing) (confirmation, error) {
	answer := c.answers[0]
	c.answers = c.answers[1:]
	if answer == unroutable && mandatory {
		c.returns <- amqp.Return{MessageId: msg.MessageId}
	}
	return answer, nil
}

func (c *fakeChannel) Close() error { return nil }

func (a brokerAnswer) WaitContext(ctx context.Context) (bool, error) {
	if a == silence {
		<-ctx.Done()
		return false, ctx.Err()
	}
	// The broker also acks a message that it returned.
	return a != nack, nil
}

func newTestPublisher(answers ...brokerAnswer) (*amqpPublisher, *fakeChannel) {
	ch := &fakeChannel{answers: answers, returns: make(chan amqp.Return, 1)}
	return &amqpPublisher{channel: ch, returns: ch.returns, confirmTimeout: 10 * time.Millisecond}, ch
}

func TestAmqpChannelPublish_WhenCancelled_StillSends(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	// Stops the send before it needs a connection
	invalid := amqp.Publishing{Headers: amqp.Table{"x": struct{}{}}}

	_, err := amqpChannel{&amqp.Channel{}}.publish(ctx, "exchange", "key", true, false, invalid)

	if err == nil || errors.Is(err, context.Canceled) {
		t.Fatalf("expected the error of the invalid header, got %v", err)
	}
}

func TestPublishEncodingJob_WhenNacked_ReturnsError(t *testing.T) {
	p, _ := newTestPublisher(nack)

	if err := p.PublishEncodingJob(context.Background(), EncodingJob{JobID: "job-1"}); err == nil {
		t.Fatal("expected an error for a nacked message")
	}
}

func TestPublishEncodingJob_WhenReturned_ReturnsError(t *testing.T) {
	p, _ := newTestPublisher(unroutable, ack)

	if err := p.PublishEncodingJob(context.Background(), EncodingJob{JobID: "job-1"}); err == nil {
		t.Fatal("expected an error for a returned message")
	}
	if err := p.PublishEncodingJob(context.Background(), EncodingJob{JobID: "job-2"}); err != nil {
		t.Fatalf("next message: unexpected error: %v", err)
	}
}

func TestPublishEncodingJob_WhenConfirmNeverArrives_StaysUsable(t *testing.T) {
	p, ch := newTestPublisher(silence, ack)

	err := p.PublishEncodingJob(context.Background(), EncodingJob{JobID: "job-1"})
	if !errors.Is(err, context.DeadlineExceeded) {
		t.Fatalf("error = %v, want %v", err, context.DeadlineExceeded)
	}

	// The late return of the first message says nothing about the second one.
	ch.returns <- amqp.Return{MessageId: "job-1"}
	if err := p.PublishEncodingJob(context.Background(), EncodingJob{JobID: "job-2"}); err != nil {
		t.Fatalf("next message: unexpected error: %v", err)
	}
}

func TestPublishEncodingJob_WithoutConnection_ReturnsError(t *testing.T) {
	p := NewPublisher(&amqpconn.Conn{}, config.RabbitMQConfig{})

	err := p.PublishEncodingJob(context.Background(), EncodingJob{JobID: "job-1"})
	if !errors.Is(err, amqp.ErrClosed) {
		t.Fatalf("error = %v, want %v", err, amqp.ErrClosed)
	}
	if err := p.Close(); err != nil {
		t.Fatalf("Close() without a channel: %v", err)
	}
}
