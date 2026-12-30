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

func TestHandleMessage_SubscriptionCancelled_ShowsReadableDate(t *testing.T) {
	_, body := handleSubscription(t, "subscription.cancelled", sample(t, "subscription.subscription.cancelled.json"))

	if body != "Aboneliğiniz iptal edildi. 29.01.2027 tarihine kadar erişiminiz devam edecektir." {
		t.Fatalf("body = %q", body)
	}
}

func TestHandleMessage_SubscriptionExpired_NotifiesUser(t *testing.T) {
	userID, body := handleSubscription(t, "subscription.expired", sample(t, "subscription.subscription.expired.json"))

	if userID != testUserID || body != "Abonelik planınız sona erdi. Hesabınız ücretsiz plana geçirildi." {
		t.Fatalf("user = %q, body = %q", userID, body)
	}
}

func TestFormatDate(t *testing.T) {
	for value, want := range map[string]string{
		"2027-01-29T10:15:30.1234567Z": "29.01.2027",
		"2027-01-29T10:15:30+00:00":    "29.01.2027",
		"not a date":                   "not a date",
	} {
		if got := formatDate(value); got != want {
			t.Errorf("formatDate(%q) = %q, want %q", value, got, want)
		}
	}
}
