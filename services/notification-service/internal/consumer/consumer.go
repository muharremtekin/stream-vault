package consumer

import (
	"context"
	"fmt"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/rs/zerolog/log"

	"github.com/streamvault/notification-service/internal/amqpconn"
	"github.com/streamvault/notification-service/internal/dispatcher"
)

// baseConsumer provides shared reconnection and lifecycle logic for all consumers.
// Only the goroutine that runs Start touches channel, which is nil until reconnect.
type baseConsumer struct {
	conn     *amqpconn.Conn
	channel  *amqp.Channel
	queue    string
	prefetch int
	done     chan struct{}
}

func newBaseConsumer(conn *amqpconn.Conn, queue string, prefetch int) *baseConsumer {
	return &baseConsumer{
		conn:     conn,
		queue:    queue,
		prefetch: prefetch,
		done:     make(chan struct{}),
	}
}

// consume registers as a consumer and returns the delivery channel.
func (b *baseConsumer) consume(tag string) (<-chan amqp.Delivery, error) {
	return b.channel.Consume(
		b.queue,
		tag,
		false, // auto-ack
		false, // exclusive
		false, // no-local
		false, // no-wait
		nil,
	)
}

// reconnect recreates the AMQP channel with exponential backoff.
func (b *baseConsumer) reconnect(ctx context.Context) bool {
	backoff := time.Second
	// Short, because amqpconn already waits between dials and a failed attempt here is free.
	maxBackoff := 5 * time.Second

	for {
		select {
		case <-b.done:
			return false
		case <-ctx.Done():
			return false
		case <-time.After(backoff):
		}

		log.Info().Str("queue", b.queue).Dur("backoff", backoff).Msg("attempting consumer channel recreation")

		ch, err := b.conn.Channel()
		if err != nil {
			log.Error().Err(err).Str("queue", b.queue).Msg("failed to recreate consumer channel")
			backoff = min(backoff*2, maxBackoff)
			continue
		}

		if err := ch.Qos(b.prefetch, 0, false); err != nil {
			log.Error().Err(err).Str("queue", b.queue).Msg("failed to set prefetch on new channel")
			ch.Close()
			backoff = min(backoff*2, maxBackoff)
			continue
		}

		if b.channel != nil {
			b.channel.Close()
		}
		b.channel = ch
		log.Info().Str("queue", b.queue).Msg("consumer channel recreated")
		return true
	}
}

// stop signals the consumer to stop. The channel closes together with the
// connection, so that a message in progress can still be acked.
func (b *baseConsumer) stop() {
	close(b.done)
}

// notify sends the notification and settles the message. Only saving is retried:
// the e-mail is already on its way by then and must not go out twice.
func notify(ctx context.Context, msg amqp.Delivery, d *dispatcher.Dispatcher, req *dispatcher.DispatchRequest) {
	notification := d.Dispatch(ctx, req)

	saved := retryOrDeadLetter(ctx, msg, retryDelays, func() error {
		if err := d.Save(ctx, notification); err != nil {
			return fmt.Errorf("saving %s notification for user %q: %w", req.Type, req.UserID, err)
		}
		return nil
	})
	if !saved {
		return
	}
	if err := msg.Ack(false); err != nil {
		log.Error().Err(err).Str("user_id", req.UserID).Msg("ack failed")
	}
}
