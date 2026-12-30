package consumer

import (
	"context"
	"encoding/json"
	"fmt"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/rs/zerolog/log"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"

	"github.com/streamvault/recommendation-service/internal/amqpconn"
	"github.com/streamvault/recommendation-service/internal/cache"
	"github.com/streamvault/recommendation-service/internal/config"
	"github.com/streamvault/recommendation-service/internal/model"
	"github.com/streamvault/recommendation-service/internal/repository"
	"github.com/streamvault/recommendation-service/internal/telemetry"
)

// WatchConsumer consumes watch.completed events and records interactions.
type WatchConsumer struct {
	base  *baseConsumer
	repo  *repository.Repository
	cache *cache.Cache
}

// NewWatchConsumer creates a new WatchConsumer.
func NewWatchConsumer(conn *amqpconn.Conn, cfg config.RabbitMQConfig, repo *repository.Repository, cache *cache.Cache) *WatchConsumer {
	return &WatchConsumer{base: newBaseConsumer(conn, cfg.WatchQueue, cfg.Prefetch), repo: repo, cache: cache}
}

// Start begins consuming messages with reconnection logic.
func (c *WatchConsumer) Start(ctx context.Context) {
	for c.base.reconnect(ctx) {
		if err := c.consumeLoop(ctx); err != nil {
			log.Error().Err(err).Msg("watch consumer loop exited with error")
		}

		select {
		case <-c.base.done:
			log.Info().Msg("watch consumer stopping (done signal)")
			return
		case <-ctx.Done():
			log.Info().Msg("watch consumer stopping (context cancelled)")
			return
		default:
		}
	}
}

// Stop signals the consumer to stop.
func (c *WatchConsumer) Stop() {
	c.base.stop()
}

func (c *WatchConsumer) consumeLoop(ctx context.Context) error {
	msgs, err := c.base.consume("recommendation-watch-consumer")
	if err != nil {
		return fmt.Errorf("failed to start consuming: %w", err)
	}

	log.Info().Str("queue", c.base.queue).Msg("watch consumer started")

	for {
		select {
		case msg, ok := <-msgs:
			if !ok {
				return fmt.Errorf("delivery channel closed")
			}
			c.handleMessage(ctx, msg)
		case <-c.base.done:
			return nil
		case <-ctx.Done():
			return nil
		}
	}
}

var watchTracer = otel.Tracer("recommendation-service/consumer/watch")

func (c *WatchConsumer) handleMessage(ctx context.Context, msg amqp.Delivery) {
	ctx = telemetry.ExtractAMQP(ctx, msg.Headers)
	ctx, span := watchTracer.Start(ctx, "rabbitmq.consume",
		trace.WithSpanKind(trace.SpanKindConsumer),
		trace.WithAttributes(
			attribute.String("messaging.system", "rabbitmq"),
			attribute.String("messaging.source.name", c.base.queue),
			attribute.String("messaging.operation", "receive"),
		),
	)
	defer span.End()

	var event model.Event
	if err := json.Unmarshal(msg.Body, &event); err != nil {
		log.Error().Err(err).Msg("failed to unmarshal watch event envelope")
		msg.Nack(false, false)
		return
	}

	log.Info().
		Str("event_id", event.EventID).
		Str("event_type", event.EventType).
		Str("correlation_id", event.CorrelationID).
		Msg("received watch event")

	var data model.WatchEventData
	if err := json.Unmarshal(event.Data, &data); err != nil {
		log.Error().Err(err).Str("event_id", event.EventID).Msg("failed to unmarshal watch event data")
		msg.Nack(false, false)
		return
	}

	if data.ContentID == "" {
		log.Error().Str("event_id", event.EventID).Msg("watch event without contentId")
		msg.Nack(false, false)
		return
	}

	// Determine interaction type based on completion percentage
	interactionType := model.InteractionView
	completionPct := data.CompletionPct
	if completionPct >= 90 {
		interactionType = model.InteractionComplete
		completionPct = 100
	}

	interaction := &model.Interaction{
		UserID:          data.UserID,
		ContentID:       data.ContentID,
		InteractionType: interactionType,
		CompletionPct:   completionPct,
	}

	if !retryOrDeadLetter(ctx, msg, retryDelays, func() error {
		if err := c.repo.CreateInteraction(ctx, interaction); err != nil {
			return fmt.Errorf("creating watch interaction of user %s with content %s: %w", data.UserID, data.ContentID, err)
		}
		return nil
	}) {
		return
	}

	// Refresh user profile asynchronously (best-effort)
	refreshUserProfile(ctx, c.repo, c.cache, data.UserID)

	// Invalidate cached recommendations
	c.cache.InvalidateRecommendations(ctx, data.UserID)

	log.Info().
		Str("user_id", data.UserID).
		Str("content_id", data.ContentID).
		Str("type", string(interactionType)).
		Float64("completion_pct", completionPct).
		Msg("watch interaction recorded")

	msg.Ack(false)
}
