package model

import "encoding/json"

// Event is the standard camelCase envelope used by catalog-service events.
type Event struct {
	EventID       string          `json:"eventId"`
	EventType     string          `json:"eventType"`
	Timestamp     string          `json:"timestamp"`
	Source        string          `json:"source"`
	CorrelationID string          `json:"correlationId"`
	Data          json.RawMessage `json:"data"`
}

// ContentCreatedData is the data payload inside a catalog content.created event.
type ContentCreatedData struct {
	ContentID   string   `json:"contentId"`
	ContentType string   `json:"contentType"`
	Title       string   `json:"title"`
	Genres      []string `json:"genres"`
	ReleaseYear int      `json:"releaseYear"`
	Director    string   `json:"director,omitempty"`
	Tags        []string `json:"tags,omitempty"`
}

// Unwrap splits a message body into its envelope and payload. Messages published
// before the envelope are flat, so for them the whole body is the payload.
func Unwrap(body []byte) (Event, []byte, error) {
	var event Event
	if err := json.Unmarshal(body, &event); err != nil {
		return Event{}, nil, err
	}
	if len(event.Data) == 0 || string(event.Data) == "null" {
		return Event{}, body, nil
	}
	return event, event.Data, nil
}

// Subscription event field names also match the older PascalCase messages,
// because encoding/json ignores case.

// SubscriptionCreatedData is the payload for subscription.created events.
type SubscriptionCreatedData struct {
	SubscriptionID string `json:"subscriptionId"`
	UserID         string `json:"userId"`
	PlanID         string `json:"planId"`
	PlanName       string `json:"planName"`
	Tier           string `json:"tier"`
	PeriodStart    string `json:"periodStart"`
	PeriodEnd      string `json:"periodEnd"`
}

// SubscriptionCancelledData is the payload for subscription.cancelled events.
type SubscriptionCancelledData struct {
	SubscriptionID string `json:"subscriptionId"`
	UserID         string `json:"userId"`
	CancelledAt    string `json:"cancelledAt"`
	PeriodEnd      string `json:"periodEnd"`
}

// PlanChangedData is the payload for plan.changed events.
type PlanChangedData struct {
	SubscriptionID string `json:"subscriptionId"`
	UserID         string `json:"userId"`
	OldPlanID      string `json:"oldPlanId"`
	OldTier        string `json:"oldTier"`
	NewPlanID      string `json:"newPlanId"`
	NewTier        string `json:"newTier"`
	ChangedAt      string `json:"changedAt"`
}

// SubscriptionExpiredData is the payload for subscription.expired events.
type SubscriptionExpiredData struct {
	SubscriptionID string `json:"subscriptionId"`
	UserID         string `json:"userId"`
	PlanID         string `json:"planId"`
	PeriodEnd      string `json:"periodEnd"`
	ExpiredAt      string `json:"expiredAt"`
}

// Encoding events carry snake_case data. Older messages have the envelope fields
// in snake_case next to the data.

// EncodingResultEvent is the payload for job.completed and job.failed events.
type EncodingResultEvent struct {
	EventID       string `json:"event_id"`
	EventType     string `json:"event_type"`
	Timestamp     string `json:"timestamp"`
	Source        string `json:"source"`
	CorrelationID string `json:"correlation_id"`
	JobID         string `json:"job_id"`
	ContentID     string `json:"content_id"`
	Status        string `json:"status"`
	ErrorMessage  string `json:"error_message,omitempty"`
	CompletedAt   string `json:"completed_at"`
	RequestedBy   string `json:"requested_by"`
}

// DecodeEncodingResult reads an encoding result in either form.
func DecodeEncodingResult(body []byte) (EncodingResultEvent, error) {
	envelope, payload, err := Unwrap(body)
	if err != nil {
		return EncodingResultEvent{}, err
	}
	var event EncodingResultEvent
	if err := json.Unmarshal(payload, &event); err != nil {
		return EncodingResultEvent{}, err
	}
	if envelope.Data != nil {
		event.EventID = envelope.EventID
		event.EventType = envelope.EventType
		event.Timestamp = envelope.Timestamp
		event.Source = envelope.Source
		event.CorrelationID = envelope.CorrelationID
	}
	return event, nil
}
