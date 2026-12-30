// Package amqpconn keeps one RabbitMQ connection open for the life of the service.
package amqpconn

import (
	"context"
	"sync/atomic"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/rs/zerolog/log"
)

const (
	dialTimeout = 5 * time.Second
	minBackoff  = time.Second
	maxBackoff  = 30 * time.Second
)

// Conn is a RabbitMQ connection that dials again when the broker goes away.
// Channels do not survive that: their owners open a new one with Channel.
type Conn struct {
	url  string
	conn atomic.Pointer[amqp.Connection]
	stop context.CancelFunc
	done chan struct{}
}

// Open returns at once and connects in the background.
func Open(url string) *Conn {
	ctx, stop := context.WithCancel(context.Background())
	c := &Conn{url: url, stop: stop, done: make(chan struct{})}
	go c.run(ctx)
	return c
}

// Channel returns amqp.ErrClosed while there is no connection.
func (c *Conn) Channel() (*amqp.Channel, error) {
	if c.IsClosed() {
		return nil, amqp.ErrClosed
	}
	return c.conn.Load().Channel()
}

// IsClosed reports whether the service is without a connection right now.
func (c *Conn) IsClosed() bool {
	conn := c.conn.Load()
	return conn == nil || conn.IsClosed()
}

// Close stops reconnecting and closes the connection. Call it last on shutdown,
// so that running requests can still publish.
func (c *Conn) Close() {
	c.stop()
	<-c.done
}

func (c *Conn) run(ctx context.Context) {
	defer close(c.done)

	backoff := minBackoff
	for {
		conn, err := amqp.DialConfig(c.url, amqp.Config{
			Dial:      amqp.DefaultDial(dialTimeout),
			Heartbeat: 10 * time.Second,
			Locale:    "en_US",
		})
		if err != nil {
			log.Warn().Err(err).Dur("retry_in", backoff).Msg("rabbitmq connection failed")
		} else {
			backoff = minBackoff
			closed := conn.NotifyClose(make(chan *amqp.Error, 1))
			c.conn.Store(conn)
			log.Info().Msg("connected to rabbitmq")

			select {
			case <-ctx.Done():
				_ = conn.Close()
				return
			case reason := <-closed:
				log.Warn().Interface("reason", reason).Msg("rabbitmq connection lost")
			}
		}

		select {
		case <-ctx.Done():
			return
		case <-time.After(backoff):
		}
		backoff = min(backoff*2, maxBackoff)
	}
}
