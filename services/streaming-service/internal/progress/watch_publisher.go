package progress

import (
	"context"
	"errors"
	"fmt"
	"time"

	"github.com/google/uuid"
	"github.com/redis/go-redis/v9"
	"github.com/rs/zerolog/log"

	"github.com/streamvault/streaming-service/internal/messaging"
)

type watchCompletedPublisher struct {
	publisher messaging.Publisher
	redis     *redis.Client
	dedupTTL  time.Duration
}

func NewWatchCompletedPublisher(pub messaging.Publisher, redisClient *redis.Client, dedupTTL time.Duration) WatchCompletedPublisher {
	return &watchCompletedPublisher{
		publisher: pub,
		redis:     redisClient,
		dedupTTL:  dedupTTL,
	}
}

func (w *watchCompletedPublisher) PublishWatchCompleted(ctx context.Context, userID, contentID string, percentage float64) error {
	dedupKey := fmt.Sprintf("watch-completed:%s:%s", userID, contentID)

	ok, err := w.redis.SetNX(ctx, dedupKey, "1", w.dedupTTL).Result()
	if err != nil {
		return fmt.Errorf("checking dedup key: %w", err)
	}
	if !ok {
		return nil
	}

	now := time.Now().UTC()
	event := messaging.WatchCompletedEvent{
		EventID:       uuid.New().String(),
		EventType:     "streaming.watch.completed",
		Timestamp:     now.Format(time.RFC3339),
		Source:        "streaming-service",
		CorrelationID: uuid.New().String(),
		Data: messaging.WatchCompletedData{
			UserID:               userID,
			ContentID:            contentID,
			CompletionPercentage: percentage,
			WatchedAt:            now.Format(time.RFC3339),
		},
	}

	err = w.publisher.PublishWatchCompleted(ctx, event)
	// Let the next progress save try again. Not after a timeout: the event is
	// already sent then and usually still arrives.
	if err != nil && !errors.Is(err, context.DeadlineExceeded) && !errors.Is(err, context.Canceled) {
		if delErr := w.redis.Del(context.WithoutCancel(ctx), dedupKey).Err(); delErr != nil {
			log.Warn().Err(delErr).Str("key", dedupKey).Msg("failed to release the watch completed key")
		}
	}
	return err
}
