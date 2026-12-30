package messaging

import (
	"context"
	"encoding/json"
	"fmt"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/redis/go-redis/v9"
	"github.com/rs/zerolog/log"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"

	"github.com/streamvault/streaming-service/internal/amqpconn"
	"github.com/streamvault/streaming-service/internal/config"
	"github.com/streamvault/streaming-service/internal/telemetry"
)

type EncodingResult struct {
	// Event envelope fields (Rule 3.4)
	EventID       string `json:"event_id,omitempty"`
	EventType     string `json:"event_type,omitempty"`
	Timestamp     string `json:"timestamp,omitempty"`
	Source        string `json:"source,omitempty"`
	CorrelationID string `json:"correlation_id,omitempty"`

	// Data fields
	JobID       string           `json:"job_id"`
	ContentID   string           `json:"content_id"`
	Status      string           `json:"status"`
	Outputs     []EncodingOutput `json:"outputs"`
	Duration    int64            `json:"duration_seconds"`
	Error       string           `json:"error_message,omitempty"`
	CompletedAt string           `json:"completed_at"`
	RequestedBy string           `json:"requested_by,omitempty"`
}

type EncodingOutput struct {
	Quality      string `json:"quality"`
	Width        int    `json:"width"`
	Height       int    `json:"height"`
	BitrateKbps  int    `json:"bitrate_kbps"`
	SegmentCount int    `json:"segment_count"`
	PlaylistPath string `json:"playlist_path"`
}

type Consumer struct {
	conn        *amqpconn.Conn
	channel     *amqp.Channel
	redisClient *redis.Client
	queueName   string
	prefetch    int
	done        chan struct{}
}

func NewConsumer(conn *amqpconn.Conn, cfg config.RabbitMQConfig, redisClient *redis.Client) *Consumer {
	return &Consumer{
		conn:        conn,
		redisClient: redisClient,
		queueName:   cfg.ResultQueue,
		prefetch:    cfg.Prefetch,
		done:        make(chan struct{}),
	}
}

// Start consumes until ctx ends or Stop is called. Only Start uses the channel,
// so it also closes it.
func (c *Consumer) Start(ctx context.Context) {
	for c.reconnect(ctx) {
		if err := c.consumeLoop(ctx); err != nil {
			log.Error().Err(err).Msg("consumer loop exited with error")
		}
	}

	log.Info().Msg("consumer stopping")
	if c.channel != nil {
		c.channel.Close()
	}
}

func (c *Consumer) consumeLoop(ctx context.Context) error {
	msgs, err := c.channel.Consume(
		c.queueName,
		"streaming-consumer",
		false, // auto-ack
		false, // exclusive
		false, // no-local
		false, // no-wait
		nil,
	)
	if err != nil {
		return fmt.Errorf("failed to start consuming: %w", err)
	}

	log.Info().Str("queue", c.queueName).Msg("consumer started")

	for {
		select {
		case msg, ok := <-msgs:
			if !ok {
				return fmt.Errorf("delivery channel closed")
			}
			c.handleResult(ctx, msg)
		case <-c.done:
			return nil
		case <-ctx.Done():
			return nil
		}
	}
}

func (c *Consumer) reconnect(ctx context.Context) bool {
	backoff := time.Second
	// Short, because amqpconn already waits between dials and a failed attempt here is free.
	maxBackoff := 5 * time.Second

	for {
		select {
		case <-c.done:
			return false
		case <-ctx.Done():
			return false
		case <-time.After(backoff):
		}

		ch, err := c.conn.Channel()
		if err != nil {
			log.Warn().Err(err).Msg("failed to open consumer channel")
			backoff = min(backoff*2, maxBackoff)
			continue
		}

		if err := ch.Qos(c.prefetch, 0, false); err != nil {
			log.Error().Err(err).Msg("failed to set consumer prefetch on new channel")
			ch.Close()
			backoff = min(backoff*2, maxBackoff)
			continue
		}

		if c.channel != nil {
			c.channel.Close()
		}
		c.channel = ch
		log.Info().Msg("consumer channel opened")
		return true
	}
}

func (c *Consumer) Stop() {
	close(c.done)
}

var consumeTracer = otel.Tracer("streaming-service/messaging")

// decodeResult reads an enveloped result, or the flat form still waiting in the queue.
func decodeResult(body []byte) (EncodingResult, error) {
	var envelope struct {
		EventID       string          `json:"eventId"`
		EventType     string          `json:"eventType"`
		Timestamp     string          `json:"timestamp"`
		Source        string          `json:"source"`
		CorrelationID string          `json:"correlationId"`
		Data          json.RawMessage `json:"data"`
	}
	var result EncodingResult
	if err := json.Unmarshal(body, &envelope); err != nil {
		return result, err
	}
	if envelope.Data == nil {
		err := json.Unmarshal(body, &result)
		return result, err
	}
	if err := json.Unmarshal(envelope.Data, &result); err != nil {
		return result, err
	}

	result.EventID = envelope.EventID
	result.EventType = envelope.EventType
	result.Timestamp = envelope.Timestamp
	result.Source = envelope.Source
	result.CorrelationID = envelope.CorrelationID
	return result, nil
}

func (c *Consumer) handleResult(ctx context.Context, msg amqp.Delivery) {
	// Extract trace context from AMQP headers.
	ctx = telemetry.ExtractAMQP(ctx, msg.Headers)
	ctx, span := consumeTracer.Start(ctx, "rabbitmq.consume",
		trace.WithSpanKind(trace.SpanKindConsumer),
		trace.WithAttributes(
			attribute.String("messaging.system", "rabbitmq"),
			attribute.String("messaging.source.name", c.queueName),
			attribute.String("messaging.operation", "receive"),
		),
	)
	defer span.End()

	result, err := decodeResult(msg.Body)
	if err != nil {
		log.Error().Err(err).Msg("failed to unmarshal encoding result")
		span.RecordError(err)
		msg.Nack(false, false)
		return
	}

	span.SetAttributes(
		attribute.String("messaging.message.id", result.EventID),
		attribute.String("job.id", result.JobID),
		attribute.String("content.id", result.ContentID),
	)

	log.Info().
		Str("event_id", result.EventID).
		Str("event_type", result.EventType).
		Str("source", result.Source).
		Str("correlation_id", result.CorrelationID).
		Str("job_id", result.JobID).
		Str("content_id", result.ContentID).
		Str("status", result.Status).
		Msg("received encoding result")

	if result.Status == "completed" {
		key := fmt.Sprintf("stream-info:%s", result.ContentID)
		data, _ := json.Marshal(result)
		cached := retryOrDeadLetter(ctx, msg, retryDelays, func() error {
			if err := c.redisClient.Set(ctx, key, data, 0).Err(); err != nil {
				span.RecordError(err)
				return fmt.Errorf("caching stream info of %s: %w", result.ContentID, err)
			}
			return nil
		})
		if !cached {
			return
		}
		log.Info().Str("content_id", result.ContentID).Msg("stream info cached")
	}

	msg.Ack(false)
}
