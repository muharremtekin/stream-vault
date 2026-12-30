package messaging

import (
	"context"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/rs/zerolog/log"
)

// retryDelays are the waits between two attempts to process a message.
var retryDelays = []time.Duration{time.Second, 5 * time.Second, 15 * time.Second, time.Minute}

// retryOrDeadLetter runs op, again after each delay while it fails. It returns
// true when op succeeded, and the caller then acks the message. When the delays
// run out, it sends the message to the dead-letter queue. When ctx ends, it
// settles nothing: RabbitMQ delivers the message again after the restart.
func retryOrDeadLetter(ctx context.Context, msg amqp.Delivery, delays []time.Duration, op func() error) bool {
	err := op()
	for _, delay := range delays {
		if err == nil || ctx.Err() != nil {
			break
		}
		log.Warn().Err(err).Dur("retry_in", delay).Msg("message processing failed, retrying")
		select {
		case <-ctx.Done():
		case <-time.After(delay):
			err = op()
		}
	}

	if err == nil {
		return true
	}
	if ctx.Err() != nil {
		return false
	}

	log.Error().Err(err).Msg("message failed after all retries, dead-lettering")
	if err := msg.Nack(false, false); err != nil {
		log.Error().Err(err).Msg("nack failed")
	}
	return false
}
