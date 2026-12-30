package dispatcher

import (
	"context"
	"time"

	"github.com/rs/zerolog/log"
	"go.mongodb.org/mongo-driver/v2/bson"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/status"

	"github.com/streamvault/notification-service/internal/metrics"
	"github.com/streamvault/notification-service/internal/store"
)

// EmailResolver looks up the e-mail address of a user. A gRPC NotFound or
// InvalidArgument status means the user has no address.
type EmailResolver interface {
	Email(ctx context.Context, userID string) (string, error)
}

// Dispatcher routes notifications to the appropriate channels based on user preferences.
type Dispatcher struct {
	notifStore  store.NotificationStore
	prefStore   store.PreferencesStore
	emailSender *EmailSender
	pushSender  *PushSender
	inAppSender *InAppSender
	emails      EmailResolver
}

// NewDispatcher creates a new Dispatcher.
func NewDispatcher(
	notifStore store.NotificationStore,
	prefStore store.PreferencesStore,
	emailSender *EmailSender,
	pushSender *PushSender,
	inAppSender *InAppSender,
	emails EmailResolver,
) *Dispatcher {
	return &Dispatcher{
		notifStore:  notifStore,
		prefStore:   prefStore,
		emailSender: emailSender,
		pushSender:  pushSender,
		inAppSender: inAppSender,
		emails:      emails,
	}
}

// DispatchRequest describes a notification to be dispatched.
type DispatchRequest struct {
	UserID        string
	Type          string
	Category      string
	Title         string
	Body          string
	Icon          string
	Action        string
	Channels      []string // "email", "push", "inapp"
	EmailSubject  string
	EmailHTMLBody string
}

// Dispatch creates a notification and sends it via the requested channels filtered by user
// preferences. The in-app channel stays pending until the caller passes the result to Save.
func (d *Dispatcher) Dispatch(ctx context.Context, req *DispatchRequest) *store.Notification {
	prefs, err := d.prefStore.Get(ctx, req.UserID)
	if err != nil {
		log.Error().Err(err).Str("user_id", req.UserID).Msg("failed to load preferences, using defaults")
		prefs = nil
	}
	if prefs == nil {
		prefs = store.DefaultPreferences(req.UserID)
	}

	now := time.Now().UTC()
	var channelStatuses []store.ChannelStatus

	for _, ch := range req.Channels {
		if !d.isChannelEnabled(prefs, ch, req.Category) {
			channelStatuses = append(channelStatuses, store.ChannelStatus{
				Channel: ch,
				Status:  "skipped",
			})
			continue
		}

		delivery := "sent"
		switch ch {
		case "email":
			if req.EmailHTMLBody != "" && d.emailSender != nil {
				delivery = d.sendEmail(ctx, req)
			} else {
				delivery = "skipped"
			}
		case "push":
			if d.pushSender != nil {
				if err := d.pushSender.Send(req.UserID, req.Title, req.Body); err != nil {
					delivery = "failed"
				}
			}
		case "inapp":
			// In-app delivery happens after the notification is saved (see Save).
			delivery = "pending"
		}

		if delivery == "sent" {
			metrics.NotificationSentTotal.WithLabelValues(ch, req.Category).Inc()
		} else if delivery == "failed" {
			metrics.NotificationFailedTotal.WithLabelValues(ch, "send_error").Inc()
		}

		cs := store.ChannelStatus{
			Channel: ch,
			Status:  delivery,
		}
		if delivery == "sent" {
			cs.SentAt = now
		}
		channelStatuses = append(channelStatuses, cs)
	}

	return &store.Notification{
		// Set before the first save, so that saving again cannot store it twice.
		ID:       bson.NewObjectID(),
		UserID:   req.UserID,
		Type:     req.Type,
		Category: req.Category,
		Title:    req.Title,
		Body:     req.Body,
		Icon:     req.Icon,
		Action:   req.Action,
		Channels: channelStatuses,
	}
}

// Save saves a dispatched notification to the store and then delivers it in-app.
// After an error nothing was delivered and the caller may try again.
func (d *Dispatcher) Save(ctx context.Context, n *store.Notification) error {
	if err := d.notifStore.Create(ctx, n); err != nil {
		return err
	}

	// Deliver in-app notification via WebSocket after save, so that the user can mark it as read.
	for i, cs := range n.Channels {
		if cs.Channel == "inapp" && cs.Status == "pending" {
			d.inAppSender.Send(n.UserID, n)
			n.Channels[i].Status = "sent"
			n.Channels[i].SentAt = time.Now().UTC()
		}
	}

	log.Info().
		Str("user_id", n.UserID).
		Str("type", n.Type).
		Str("category", n.Category).
		Int("channels", len(n.Channels)).
		Msg("notification dispatched")

	return nil
}

// sendEmail sends the request to the user's registered address and returns the
// delivery status of the channel.
func (d *Dispatcher) sendEmail(ctx context.Context, req *DispatchRequest) string {
	address, err := d.emails.Email(ctx, req.UserID)
	switch code := status.Code(err); {
	case code == codes.NotFound || code == codes.InvalidArgument || (err == nil && address == ""):
		log.Warn().Str("user_id", req.UserID).Msg("no e-mail address for user, skipping e-mail")
		return "skipped"
	case err != nil:
		log.Error().Str("user_id", req.UserID).Str("code", code.String()).Msg("failed to look up e-mail address")
		return "failed"
	}

	if err := d.emailSender.Send(address, req.EmailSubject, req.EmailHTMLBody); err != nil {
		return "failed"
	}
	return "sent"
}

// BroadcastDispatch creates and broadcasts a notification to all connected users.
// The notification is not saved per-user (only sent via WebSocket).
func (d *Dispatcher) BroadcastDispatch(ctx context.Context, req *DispatchRequest) {
	notification := &store.Notification{
		Type:      req.Type,
		Category:  req.Category,
		Title:     req.Title,
		Body:      req.Body,
		Icon:      req.Icon,
		Action:    req.Action,
		CreatedAt: time.Now().UTC(),
	}

	d.inAppSender.Broadcast(notification)

	log.Info().
		Str("type", req.Type).
		Str("category", req.Category).
		Msg("notification broadcast to all users")
}

func (d *Dispatcher) isChannelEnabled(prefs *store.NotificationPreferences, channel, category string) bool {
	var pref store.ChannelPreference
	switch channel {
	case "email":
		pref = prefs.Email
	case "push":
		pref = prefs.Push
	case "inapp":
		pref = prefs.InApp
	default:
		return false
	}

	if !pref.Enabled {
		return false
	}

	if len(pref.Categories) > 0 {
		for _, c := range pref.Categories {
			if c == category {
				return true
			}
		}
		return false
	}

	return true
}
