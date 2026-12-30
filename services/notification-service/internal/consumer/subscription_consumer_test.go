package consumer

import (
	"context"
	"testing"
)

const testUserID = "0a7d5b0e-3f2c-4c55-8a1f-6c1b2f9e4d77"

func handleSubscription(t *testing.T, routingKey string, body []byte) (string, string) {
	t.Helper()

	d, tmpl, notifications := testDependencies(t)
	c := &SubscriptionConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}
	msg, ack := delivery(routingKey, body)

	c.handleMessage(context.Background(), msg)

	if !ack.acked || len(notifications.created) != 1 {
		t.Fatalf("acked = %v, notifications = %d, want one acked notification", ack.acked, len(notifications.created))
	}
	return notifications.created[0].UserID, notifications.created[0].Body
}

func TestHandleMessage_SubscriptionEnvelope_NotifiesUser(t *testing.T) {
	userID, body := handleSubscription(t, "subscription.created", sample(t, "subscription.subscription.created.json"))

	if userID != testUserID || body != "Basic planınız başarıyla aktifleştirildi." {
		t.Fatalf("user = %q, body = %q", userID, body)
	}
}

func TestHandleMessage_SubscriptionLegacyFlat_NotifiesUser(t *testing.T) {
	flat := []byte(`{"SubscriptionId":"s1","UserId":"` + testUserID + `","OldTier":"Basic","NewTier":"Premium"}`)

	userID, body := handleSubscription(t, "plan.changed", flat)

	if userID != testUserID || body != "Planınız Basic'den Premium'e değiştirildi." {
		t.Fatalf("user = %q, body = %q", userID, body)
	}
}
