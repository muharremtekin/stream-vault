package consumer

import (
	"context"
	"errors"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
	"go.mongodb.org/mongo-driver/v2/bson"

	"github.com/streamvault/notification-service/internal/amqpconn"
	"github.com/streamvault/notification-service/internal/dispatcher"
	"github.com/streamvault/notification-service/internal/store"
	"github.com/streamvault/notification-service/internal/template"
	ws "github.com/streamvault/notification-service/internal/websocket"
)

type fakeNotificationStore struct {
	store.NotificationStore
	created []*store.Notification
}

func (s *fakeNotificationStore) Create(_ context.Context, n *store.Notification) error {
	s.created = append(s.created, n)
	return nil
}

type fakePreferencesStore struct{ store.PreferencesStore }

func (fakePreferencesStore) Get(context.Context, string) (*store.NotificationPreferences, error) {
	return nil, nil
}

type fakeAcknowledger struct{ acked, nacked bool }

func (a *fakeAcknowledger) Ack(uint64, bool) error        { a.acked = true; return nil }
func (a *fakeAcknowledger) Nack(uint64, bool, bool) error { a.nacked = true; return nil }
func (a *fakeAcknowledger) Reject(uint64, bool) error     { a.nacked = true; return nil }

func delivery(routingKey string, body []byte) (amqp.Delivery, *fakeAcknowledger) {
	ack := &fakeAcknowledger{}
	return amqp.Delivery{Acknowledger: ack, RoutingKey: routingKey, Body: body}, ack
}

func testDependencies(t *testing.T) (*dispatcher.Dispatcher, *template.Engine, *fakeNotificationStore) {
	t.Helper()

	tmpl, err := template.New()
	if err != nil {
		t.Fatalf("loading templates: %v", err)
	}
	notifications := &fakeNotificationStore{}
	d := dispatcher.NewDispatcher(notifications, fakePreferencesStore{}, nil, nil,
		dispatcher.NewInAppSender(ws.NewHub(1)), nil)
	return d, tmpl, notifications
}

func sample(t *testing.T, name string) []byte {
	t.Helper()

	dir, _ := os.Getwd()
	for ; dir != filepath.Dir(dir); dir = filepath.Dir(dir) {
		if b, err := os.ReadFile(filepath.Join(dir, "proto", "events", name)); err == nil {
			return b
		}
	}
	t.Fatalf("sample %s not found", name)
	return nil
}

// failingStore fails the first attempts to save and records the ID of each one.
type failingStore struct {
	store.NotificationStore
	failures int
	ids      []bson.ObjectID
}

func (s *failingStore) Create(_ context.Context, n *store.Notification) error {
	s.ids = append(s.ids, n.ID)
	if len(s.ids) <= s.failures {
		return errors.New("mongodb is down")
	}
	return nil
}

// countingResolver knows no address, so each e-mail attempt ends after the lookup.
type countingResolver struct{ lookups int }

func (r *countingResolver) Email(context.Context, string) (string, error) {
	r.lookups++
	return "", nil
}

// handleWithFailingStore handles an event that notifies by e-mail and in-app, with
// two attempts to save.
func handleWithFailingStore(t *testing.T, failures int) (settlement, *failingStore, *countingResolver) {
	t.Helper()

	previous := retryDelays
	retryDelays = []time.Duration{time.Millisecond}
	t.Cleanup(func() { retryDelays = previous })

	tmpl, err := template.New()
	if err != nil {
		t.Fatalf("loading templates: %v", err)
	}
	notifications, resolver := &failingStore{failures: failures}, &countingResolver{}
	d := dispatcher.NewDispatcher(notifications, fakePreferencesStore{}, dispatcher.NewEmailSender("", 0, ""), nil,
		dispatcher.NewInAppSender(ws.NewHub(1)), resolver)
	c := &SubscriptionConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}

	var got settlement
	c.handleMessage(context.Background(), amqp.Delivery{
		Acknowledger: &got,
		RoutingKey:   "subscription.created",
		Body:         sample(t, "subscription.subscription.created.json"),
	})
	return got, notifications, resolver
}

func TestHandleMessage_WhenSavingFailsOnce_DoesNotRepeatTheEmail(t *testing.T) {
	got, notifications, resolver := handleWithFailingStore(t, 1)

	if want := (settlement{acks: 1}); got != want {
		t.Fatalf("settlement = %+v, want %+v", got, want)
	}
	if resolver.lookups != 1 {
		t.Fatalf("e-mail attempts = %d, want 1", resolver.lookups)
	}
	if ids := notifications.ids; len(ids) != 2 || ids[0].IsZero() || ids[0] != ids[1] {
		t.Fatalf("saved IDs = %v, want the same ID twice", ids)
	}
}

func TestHandleMessage_WhenSavingKeepsFailing_DeadLetters(t *testing.T) {
	got, notifications, _ := handleWithFailingStore(t, 2)

	if want := (settlement{deadLetters: 1}); got != want || len(notifications.ids) != 2 {
		t.Fatalf("settlement = %+v after %d attempts, want %+v after 2", got, len(notifications.ids), want)
	}
}

func TestHandleMessage_WithInvalidJson_DeadLetters(t *testing.T) {
	d, tmpl, _ := testDependencies(t)

	for name, handle := range map[string]func(context.Context, amqp.Delivery){
		"content":      (&ContentConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}).handleMessage,
		"encoding":     (&EncodingConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}).handleMessage,
		"subscription": (&SubscriptionConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}).handleMessage,
	} {
		var got settlement

		handle(context.Background(), amqp.Delivery{Acknowledger: &got, Body: []byte("{broken")})

		if want := (settlement{deadLetters: 1}); got != want {
			t.Errorf("%s: settlement = %+v, want %+v", name, got, want)
		}
	}
}

func TestStop_WithoutConnection_EndsStart(t *testing.T) {
	lis, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listening: %v", err)
	}
	url := "amqp://" + lis.Addr().String()
	_ = lis.Close() // nothing answers there any more
	conn := amqpconn.Open(url)
	defer conn.Close()

	for name, c := range map[string]interface {
		Start(context.Context)
		Stop()
	}{
		"content":      NewContentConsumer(conn, "queue", 1, nil, nil),
		"encoding":     NewEncodingConsumer(conn, "queue", 1, nil, nil),
		"subscription": NewSubscriptionConsumer(conn, "queue", 1, nil, nil),
	} {
		stopped := make(chan struct{})
		go func() {
			defer close(stopped)
			c.Start(context.Background())
		}()

		c.Stop()

		select {
		case <-stopped:
		case <-time.After(5 * time.Second):
			t.Fatalf("%s: Start did not return after Stop", name)
		}
	}
}
