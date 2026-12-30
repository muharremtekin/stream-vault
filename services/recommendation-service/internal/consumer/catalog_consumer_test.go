package consumer

import (
	"context"
	"testing"

	amqp "github.com/rabbitmq/amqp091-go"
)

type fakeAck struct {
	acked, nacked, requeued bool
}

func (a *fakeAck) Ack(uint64, bool) error { a.acked = true; return nil }

func (a *fakeAck) Nack(_ uint64, _ bool, requeue bool) error {
	a.nacked, a.requeued = true, requeue
	return nil
}

func (a *fakeAck) Reject(uint64, bool) error { return nil }

// The consumer has no repository, so any attempt to write content features panics.
func deliverCatalog(body string) *fakeAck {
	c := &CatalogConsumer{base: &baseConsumer{}}
	ack := &fakeAck{}
	c.handleMessage(context.Background(), amqp.Delivery{Acknowledger: ack, Body: []byte(body)})
	return ack
}

func TestCatalogEvent_Updated_AckedWithoutWritingFeatures(t *testing.T) {
	ack := deliverCatalog(`{"eventType":"catalog.content.updated","data":{"contentId":"65f1c0a2b3d4e5f601234567","contentType":"movie","videoStatus":"Ready"}}`)

	if !ack.acked {
		t.Error("message was not acked")
	}
}

func TestCatalogEvent_EmptyContentID_DeadLettered(t *testing.T) {
	for _, eventType := range []string{"catalog.content.created", "catalog.content.updated"} {
		t.Run(eventType, func(t *testing.T) {
			ack := deliverCatalog(`{"eventType":"` + eventType + `","data":{"id":"65f1c0a2b3d4e5f601234567"}}`)

			if !ack.nacked || ack.requeued {
				t.Errorf("nacked=%v requeued=%v", ack.nacked, ack.requeued)
			}
		})
	}
}

func TestInteractionEvents_EmptyContentID_DeadLettered(t *testing.T) {
	handlers := map[string]func(context.Context, amqp.Delivery){
		"watch":  (&WatchConsumer{base: &baseConsumer{}}).handleMessage,
		"rating": (&RatingConsumer{base: &baseConsumer{}}).handleMessage,
	}
	for name, handle := range handlers {
		t.Run(name, func(t *testing.T) {
			ack := &fakeAck{}
			handle(context.Background(), amqp.Delivery{Acknowledger: ack, Body: []byte(`{"data":{"userId":"u1"}}`)})

			if !ack.nacked || ack.requeued {
				t.Errorf("nacked=%v requeued=%v", ack.nacked, ack.requeued)
			}
		})
	}
}
