package consumer

import (
	"context"
	"os"
	"path/filepath"
	"testing"

	amqp "github.com/rabbitmq/amqp091-go"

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
