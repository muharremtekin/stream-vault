package websocket

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/gorilla/websocket"
	"github.com/prometheus/client_golang/prometheus"
)

func activeConnections(t *testing.T) float64 {
	t.Helper()

	families, err := prometheus.DefaultGatherer.Gather()
	if err != nil {
		t.Fatalf("gathering metrics: %v", err)
	}
	for _, family := range families {
		if family.GetName() == "notification_ws_active_connections" {
			return family.GetMetric()[0].GetGauge().GetValue()
		}
	}
	t.Fatal("gauge not found")
	return 0
}

func TestSendToUser_WhileUnregistering_DoesNotPanic(t *testing.T) {
	before := activeConnections(t)
	hub := NewHub(1)
	go hub.Run()

	for range 200 {
		// The buffer is full after one message, so the hub drops the client
		// while the client unregisters itself.
		client := &Client{hub: hub, UserID: "user-1", send: make(chan []byte, 1)}
		hub.Register() <- client

		sent := make(chan struct{})
		go func() {
			defer close(sent)
			for range 3 {
				hub.SendToUser("user-1", &Message{Title: "hi"})
			}
		}()
		hub.Unregister(client)
		<-sent
	}
	hub.Close()

	if count, after := hub.ClientCount(), activeConnections(t); count != 0 || after != before {
		t.Fatalf("clients = %d, gauge = %v, want 0 and %v", count, after, before)
	}
}

func TestClose_WhileSending_SendsGoingAwayBeforeItReturns(t *testing.T) {
	hub := NewHub(1)
	go hub.Run()

	registered := make(chan *Client, 1)
	upgrader := websocket.Upgrader{}
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		conn, err := upgrader.Upgrade(w, r, nil)
		if err != nil {
			t.Errorf("upgrading: %v", err)
			return
		}
		client := NewClient(hub, conn, "user-1")
		hub.Register() <- client
		go client.WritePump(time.Minute)
		registered <- client
	}))
	defer srv.Close()

	conn, _, err := websocket.DefaultDialer.Dial("ws"+strings.TrimPrefix(srv.URL, "http"), nil)
	if err != nil {
		t.Fatalf("dialing: %v", err)
	}
	defer conn.Close()
	client := <-registered

	for range 100 {
		hub.SendToUser("user-1", &Message{Title: "hi"})
	}
	hub.Close()

	// A second close frame is refused, so the first one is already on its way.
	if err := client.conn.WriteControl(websocket.CloseMessage, nil, time.Now().Add(time.Second)); err != websocket.ErrCloseSent {
		t.Fatalf("close frame after Close() = %v, want %v", err, websocket.ErrCloseSent)
	}

	_ = conn.SetReadDeadline(time.Now().Add(5 * time.Second))
	for err == nil {
		_, _, err = conn.ReadMessage()
	}
	if !websocket.IsCloseError(err, websocket.CloseGoingAway) {
		t.Fatalf("connection ended with %v, want close code %d", err, websocket.CloseGoingAway)
	}
}
