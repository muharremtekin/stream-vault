package consumer

import (
	"context"
	"testing"

	"github.com/streamvault/notification-service/internal/model"
)

const legacyEncodingResult = `{"event_id":"e1","event_type":"encoding.job.completed","correlation_id":"c1",` +
	`"job_id":"j1","content_id":"m1","status":"completed","completed_at":"2026-12-30T10:15:30Z",` +
	`"requested_by":"0a7d5b0e-3f2c-4c55-8a1f-6c1b2f9e4d77"}`

func checkEncodingResult(t *testing.T, body []byte) {
	t.Helper()

	event, err := model.DecodeEncodingResult(body)
	if err != nil {
		t.Fatalf("decoding: %v", err)
	}
	if event.EventID == "" || event.EventType != "encoding.job.completed" || event.CorrelationID == "" ||
		event.JobID == "" || event.ContentID == "" || event.Status != "completed" || event.RequestedBy != testUserID {
		t.Fatalf("fields missing after decoding: %+v", event)
	}
}

func TestDecodeEncodingResult_EnvelopeSample_Decodes(t *testing.T) {
	checkEncodingResult(t, sample(t, "encoding.job.completed.json"))
}

func TestDecodeEncodingResult_LegacyFlat_Decodes(t *testing.T) {
	checkEncodingResult(t, []byte(legacyEncodingResult))
}

func TestHandleMessage_EncodingResult_NotifiesRequester(t *testing.T) {
	for routingKey, name := range map[string]string{
		"job.completed": "encoding.job.completed.json",
		"job.failed":    "encoding.job.failed.json",
	} {
		d, tmpl, notifications := testDependencies(t)
		c := &EncodingConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}
		msg, ack := delivery(routingKey, sample(t, name))

		c.handleMessage(context.Background(), msg)

		if !ack.acked || len(notifications.created) != 1 || notifications.created[0].UserID != testUserID {
			t.Errorf("%s: acked = %v, notifications = %+v", routingKey, ack.acked, notifications.created)
		}
	}
}

func TestHandleMessage_EncodingResultWithoutRequester_AcksAndSkips(t *testing.T) {
	d, tmpl, notifications := testDependencies(t)
	c := &EncodingConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}
	msg, ack := delivery("job.completed", []byte(`{"job_id":"j1","content_id":"m1","status":"completed"}`))

	c.handleMessage(context.Background(), msg)

	if !ack.acked || len(notifications.created) != 0 {
		t.Fatalf("acked = %v, notifications = %d, want ack without a notification", ack.acked, len(notifications.created))
	}
}
