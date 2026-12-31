package messaging

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"sync"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/rs/zerolog/log"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"

	"github.com/streamvault/streaming-service/internal/amqpconn"
	"github.com/streamvault/streaming-service/internal/config"
	"github.com/streamvault/streaming-service/internal/telemetry"
)

// confirmTimeout bounds the wait for the broker, because publish holds the mutex meanwhile.
const confirmTimeout = 5 * time.Second

type EncodingJob struct {
	JobID        string    `json:"job_id"`
	ContentID    string    `json:"content_id"`
	SourcePath   string    `json:"source_path"`
	SourceBucket string    `json:"source_bucket"`
	RequestedBy  string    `json:"requested_by"`
	CreatedAt    time.Time `json:"created_at"`
}

type WatchCompletedEvent struct {
	EventID       string             `json:"eventId"`
	EventType     string             `json:"eventType"`
	Timestamp     string             `json:"timestamp"`
	Source        string             `json:"source"`
	CorrelationID string             `json:"correlationId"`
	Data          WatchCompletedData `json:"data"`
}

type WatchCompletedData struct {
	UserID               string  `json:"userId"`
	ContentID            string  `json:"contentId"`
	CompletionPercentage float64 `json:"completionPercentage"`
	WatchedAt            string  `json:"watchedAt"`
}

type Publisher interface {
	PublishEncodingJob(ctx context.Context, job EncodingJob) error
	PublishWatchCompleted(ctx context.Context, event WatchCompletedEvent) error
	Close() error
}

// publishChannel is what publish needs from a channel, small enough to fake in tests.
type publishChannel interface {
	publish(ctx context.Context, exchange, routingKey string, mandatory, immediate bool, msg amqp.Publishing) (confirmation, error)
	Close() error
}

type confirmation interface {
	WaitContext(ctx context.Context) (acked bool, err error)
}

// amqpChannel exists because tests cannot build an *amqp.DeferredConfirmation.
type amqpChannel struct{ *amqp.Channel }

// publish also sends when the request is already cancelled. Its caller takes a
// context error for "sent, but not confirmed in time".
func (c amqpChannel) publish(_ context.Context, exchange, routingKey string, mandatory, immediate bool, msg amqp.Publishing) (confirmation, error) {
	return c.PublishWithDeferredConfirm(exchange, routingKey, mandatory, immediate, msg)
}

type amqpPublisher struct {
	mu              sync.Mutex
	conn            *amqpconn.Conn
	channel         publishChannel
	returns         <-chan amqp.Return
	confirmTimeout  time.Duration
	exchange        string
	routingKey      string
	watchExchange   string
	watchRoutingKey string
}

func NewPublisher(conn *amqpconn.Conn, cfg config.RabbitMQConfig) Publisher {
	return &amqpPublisher{
		conn:            conn,
		confirmTimeout:  confirmTimeout,
		exchange:        cfg.Exchange,
		routingKey:      cfg.PublishRoutingKey,
		watchExchange:   cfg.WatchExchange,
		watchRoutingKey: cfg.WatchRoutingKey,
	}
}

func (p *amqpPublisher) recreateChannel() error {
	if p.channel != nil {
		p.channel.Close()
	}
	ch, err := p.conn.Channel()
	if err != nil {
		return fmt.Errorf("opening rabbitmq channel: %w", err)
	}
	if err := ch.Confirm(false); err != nil {
		ch.Close()
		return fmt.Errorf("enabling publisher confirms: %w", err)
	}
	// Returns can arrive after publish stopped waiting. A full buffer would block
	// the whole connection, so leave room for more than one.
	p.returns = ch.NotifyReturn(make(chan amqp.Return, 16))
	p.channel = amqpChannel{ch}
	log.Info().Msg("rabbitmq publisher channel opened")
	return nil
}

var publishTracer = otel.Tracer("streaming-service/messaging")

func (p *amqpPublisher) publish(ctx context.Context, exchange, routingKey string, messageID string, body []byte) error {
	p.mu.Lock()
	defer p.mu.Unlock()

	ctx, span := publishTracer.Start(ctx, "rabbitmq.publish",
		trace.WithSpanKind(trace.SpanKindProducer),
		trace.WithAttributes(
			attribute.String("messaging.system", "rabbitmq"),
			attribute.String("messaging.destination.name", exchange),
			attribute.String("messaging.rabbitmq.routing_key", routingKey),
			attribute.String("messaging.message.id", messageID),
		),
	)
	defer span.End()

	headers := telemetry.InjectAMQP(ctx, nil)

	publishing := amqp.Publishing{
		ContentType:  "application/json",
		DeliveryMode: amqp.Persistent,
		MessageId:    messageID,
		Timestamp:    time.Now().UTC(),
		Headers:      headers,
		Body:         body,
	}

	if p.channel == nil {
		if err := p.recreateChannel(); err != nil {
			return err
		}
	}

	confirm, err := p.channel.publish(ctx, exchange, routingKey, true, false, publishing)
	if err != nil {
		log.Warn().Err(err).Msg("publish failed, attempting channel recreation")
		if recreateErr := p.recreateChannel(); recreateErr != nil {
			return fmt.Errorf("publish (channel recreation failed): %w", recreateErr)
		}
		confirm, err = p.channel.publish(ctx, exchange, routingKey, true, false, publishing)
		if err != nil {
			return fmt.Errorf("publish (retry failed): %w", err)
		}
	}

	return p.waitConfirm(ctx, confirm, messageID)
}

// waitConfirm returns nil once the broker has put the message into a queue.
// After a timeout the channel stays in use: every message has its own confirm,
// and opening a new channel could block on the same slow broker.
func (p *amqpPublisher) waitConfirm(ctx context.Context, confirm confirmation, messageID string) error {
	ctx, cancel := context.WithTimeout(ctx, p.confirmTimeout)
	defer cancel()

	acked, err := confirm.WaitContext(ctx)
	returned := p.wasReturned(messageID)
	if err != nil {
		return fmt.Errorf("waiting for publisher confirm: %w", err)
	}
	if !acked {
		return errors.New("message not confirmed by the broker")
	}
	if returned {
		return errors.New("message returned by the broker: no queue is bound to its routing key")
	}
	return nil
}

// wasReturned empties the returns. The broker sends a return before the confirm
// of the same message, so it is already here when the confirm is.
func (p *amqpPublisher) wasReturned(messageID string) bool {
	returned := false
	for {
		select {
		case ret, ok := <-p.returns:
			if !ok {
				return returned
			}
			returned = returned || ret.MessageId == messageID
		default:
			return returned
		}
	}
}

func (p *amqpPublisher) PublishEncodingJob(ctx context.Context, job EncodingJob) error {
	body, err := json.Marshal(job)
	if err != nil {
		return fmt.Errorf("marshalling encoding job: %w", err)
	}

	if err := p.publish(ctx, p.exchange, p.routingKey, job.JobID, body); err != nil {
		return fmt.Errorf("publishing encoding job: %w", err)
	}

	log.Info().Str("job_id", job.JobID).Str("content_id", job.ContentID).Msg("encoding job published")
	return nil
}

func (p *amqpPublisher) PublishWatchCompleted(ctx context.Context, event WatchCompletedEvent) error {
	body, err := json.Marshal(event)
	if err != nil {
		return fmt.Errorf("marshalling watch completed event: %w", err)
	}

	if err := p.publish(ctx, p.watchExchange, p.watchRoutingKey, event.EventID, body); err != nil {
		return fmt.Errorf("publishing watch completed event: %w", err)
	}

	log.Info().
		Str("userId", event.Data.UserID).
		Str("contentId", event.Data.ContentID).
		Float64("percentage", event.Data.CompletionPercentage).
		Msg("watch completed event published")
	return nil
}

func (p *amqpPublisher) Close() error {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.channel != nil {
		return p.channel.Close()
	}
	return nil
}
