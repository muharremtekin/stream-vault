package websocket

import (
	"encoding/json"
	"sync"
	"time"

	"github.com/gorilla/websocket"
	"github.com/rs/zerolog/log"

	"github.com/streamvault/notification-service/internal/metrics"
)

// Hub manages WebSocket client connections grouped by user ID.
type Hub struct {
	clients    map[string]map[*Client]bool
	register   chan *Client
	unregister chan *Client
	done       chan struct{}
	stopped    chan struct{}
	mu         sync.RWMutex
	maxPerUser int
}

// NewHub creates a new Hub.
func NewHub(maxConnectionsPerUser int) *Hub {
	return &Hub{
		clients:    make(map[string]map[*Client]bool),
		register:   make(chan *Client),
		unregister: make(chan *Client),
		done:       make(chan struct{}),
		stopped:    make(chan struct{}),
		maxPerUser: maxConnectionsPerUser,
	}
}

// Register returns the registration channel for adding clients.
func (h *Hub) Register() chan<- *Client {
	return h.register
}

// Run processes register/unregister events. Must be run as a goroutine.
func (h *Hub) Run() {
	defer close(h.stopped)

	for {
		select {
		case <-h.done:
			h.closeAllClients()
			log.Info().Msg("websocket hub stopped")
			return
		case client := <-h.register:
			h.mu.Lock()
			if h.clients[client.UserID] == nil {
				h.clients[client.UserID] = make(map[*Client]bool)
			}
			if len(h.clients[client.UserID]) >= h.maxPerUser {
				h.mu.Unlock()
				log.Warn().
					Str("user_id", client.UserID).
					Int("max", h.maxPerUser).
					Msg("max websocket connections per user reached, closing new connection")
				close(client.send)
				client.conn.Close()
				continue
			}
			h.clients[client.UserID][client] = true
			h.mu.Unlock()
			metrics.NotificationWSActiveConnections.Inc()
			log.Debug().
				Str("user_id", client.UserID).
				Int("total", h.ClientCount()).
				Msg("websocket client registered")

		case client := <-h.unregister:
			h.mu.Lock()
			h.removeLocked(client)
			h.mu.Unlock()
			log.Debug().
				Str("user_id", client.UserID).
				Int("total", h.ClientCount()).
				Msg("websocket client unregistered")
		}
	}
}

// removeLocked forgets a client and closes its send channel. It does nothing for
// a client that is already gone. The caller must hold h.mu for writing.
func (h *Hub) removeLocked(client *Client) {
	conns := h.clients[client.UserID]
	if !conns[client] {
		return
	}
	delete(conns, client)
	if len(conns) == 0 {
		delete(h.clients, client.UserID)
	}
	close(client.send)
	metrics.NotificationWSActiveConnections.Dec()
}

// SendToUser sends a message to all connections of a specific user.
func (h *Hub) SendToUser(userID string, msg *Message) {
	data, err := json.Marshal(msg)
	if err != nil {
		log.Error().Err(err).Str("user_id", userID).Msg("failed to marshal ws message")
		return
	}

	// Held for the whole loop: nobody may close a send channel while we write to it.
	h.mu.Lock()
	defer h.mu.Unlock()

	for client := range h.clients[userID] {
		select {
		case client.send <- data:
			metrics.NotificationWSMessagesSentTotal.Inc()
		default:
			h.removeLocked(client)
		}
	}
}

// Broadcast sends a message to all connected clients.
func (h *Hub) Broadcast(msg *Message) {
	data, err := json.Marshal(msg)
	if err != nil {
		log.Error().Err(err).Msg("failed to marshal broadcast ws message")
		return
	}

	h.mu.RLock()
	defer h.mu.RUnlock()

	for _, conns := range h.clients {
		for client := range conns {
			select {
			case client.send <- data:
				metrics.NotificationWSMessagesSentTotal.Inc()
			default:
			}
		}
	}
}

// ClientCount returns the total number of active connections.
func (h *Hub) ClientCount() int {
	h.mu.RLock()
	defer h.mu.RUnlock()
	count := 0
	for _, conns := range h.clients {
		count += len(conns)
	}
	return count
}

// UserClientCount returns the number of active connections for a user.
func (h *Hub) UserClientCount(userID string) int {
	h.mu.RLock()
	defer h.mu.RUnlock()
	return len(h.clients[userID])
}

// Close signals the hub to shut down. It sends WebSocket close frames
// (1001 Going Away) to all connected clients and waits until the Run loop has stopped.
func (h *Hub) Close() {
	close(h.done)
	<-h.stopped
}

// Unregister sends the client to the unregister channel, or returns
// immediately if the hub is already shutting down.
func (h *Hub) Unregister(client *Client) {
	select {
	case h.unregister <- client:
	case <-h.done:
	}
}

func (h *Hub) closeAllClients() {
	h.mu.Lock()
	defer h.mu.Unlock()

	closeMsg := websocket.FormatCloseMessage(websocket.CloseGoingAway, "server shutting down")
	// One deadline for all clients, so that stuck ones cannot add up and hold the shutdown.
	deadline := time.Now().Add(writeWait)
	for _, conns := range h.clients {
		for client := range conns {
			// WritePump may be writing too, and only WriteControl is safe next to it.
			if err := client.conn.WriteControl(websocket.CloseMessage, closeMsg, deadline); err != nil {
				log.Debug().Err(err).Str("user_id", client.UserID).Msg("websocket close frame not sent")
			}
			h.removeLocked(client)
		}
	}
}
