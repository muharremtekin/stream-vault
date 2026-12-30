package consumer

import (
	"context"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/rs/zerolog/log"

	"github.com/streamvault/notification-service/internal/amqpconn"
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
