package consumer

import (
	"context"
	"errors"
	"net"
	"testing"
	"time"

	"github.com/jackc/pgx/v5/pgxpool"
	amqp "github.com/rabbitmq/amqp091-go"

	"github.com/streamvault/recommendation-service/internal/amqpconn"
	"github.com/streamvault/recommendation-service/internal/config"
	"github.com/streamvault/recommendation-service/internal/repository"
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

func TestHandleMessage_WithInvalidJson_DeadLetters(t *testing.T) {
	handlers := map[string]func(context.Context, amqp.Delivery){
		"catalog": (&CatalogConsumer{base: &baseConsumer{}}).handleMessage,
		"watch":   (&WatchConsumer{base: &baseConsumer{}}).handleMessage,
		"rating":  (&RatingConsumer{base: &baseConsumer{}}).handleMessage,
	}
	for name, handle := range handlers {
		t.Run(name, func(t *testing.T) {
			ack := &fakeAck{}
			handle(context.Background(), amqp.Delivery{Acknowledger: ack, Body: []byte(`{"eventType":`)})

			if !ack.nacked || ack.requeued {
				t.Errorf("nacked=%v requeued=%v", ack.nacked, ack.requeued)
			}
		})
	}
}

func TestHandleMessage_WhenDatabaseIsDown_RetriesThenDeadLetters(t *testing.T) {
	delays := retryDelays
	retryDelays = []time.Duration{time.Millisecond}
	t.Cleanup(func() { retryDelays = delays })

	dials := 0
	cfg, err := pgxpool.ParseConfig("postgres://user@127.0.0.1/db?sslmode=disable")
	if err != nil {
		t.Fatalf("parsing config: %v", err)
	}
	cfg.ConnConfig.DialFunc = func(context.Context, string, string) (net.Conn, error) {
		dials++
		return nil, errors.New("database is down")
	}
	pool, err := pgxpool.NewWithConfig(context.Background(), cfg)
	if err != nil {
		t.Fatalf("creating pool: %v", err)
	}
	t.Cleanup(pool.Close)
	repo := repository.New(pool)

	handlers := map[string]func(context.Context, amqp.Delivery){
		"catalog": (&CatalogConsumer{base: &baseConsumer{}, repo: repo}).handleMessage,
		"watch":   (&WatchConsumer{base: &baseConsumer{}, repo: repo}).handleMessage,
		"rating":  (&RatingConsumer{base: &baseConsumer{}, repo: repo}).handleMessage,
	}
	for name, handle := range handlers {
		t.Run(name, func(t *testing.T) {
			dials = 0
			ack := &fakeAck{}

			handle(context.Background(), amqp.Delivery{
				Acknowledger: ack,
				Body:         []byte(`{"eventType":"catalog.content.created","data":{"contentId":"65f1c0a2b3d4e5f601234567","userId":"u1"}}`),
			})

			if !ack.nacked || ack.requeued || dials != 2 {
				t.Errorf("nacked=%v requeued=%v dials=%d", ack.nacked, ack.requeued, dials)
			}
		})
	}
}

func TestStart_WithoutBroker_StopsCleanly(t *testing.T) {
	conn := amqpconn.Open("amqp://127.0.0.1:0")
	defer conn.Close()

	consumers := map[string]interface {
		Start(context.Context)
		Stop()
	}{
		"catalog": NewCatalogConsumer(conn, config.RabbitMQConfig{}, nil, nil),
		"watch":   NewWatchConsumer(conn, config.RabbitMQConfig{}, nil, nil),
		"rating":  NewRatingConsumer(conn, config.RabbitMQConfig{}, nil, nil),
	}
	for name, c := range consumers {
		t.Run(name, func(t *testing.T) {
			stopped := make(chan struct{})
			go func() {
				c.Start(context.Background())
				close(stopped)
			}()

			c.Stop()

			select {
			case <-stopped:
			case <-time.After(5 * time.Second):
				t.Fatal("consumer did not stop")
			}
		})
	}
}
