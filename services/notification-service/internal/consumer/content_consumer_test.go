package consumer

import (
	"context"
	"testing"
)

func TestHandleMessage_CatalogContentCreatedSample_Acks(t *testing.T) {
	d, tmpl, _ := testDependencies(t)
	c := &ContentConsumer{base: &baseConsumer{}, dispatcher: d, tmpl: tmpl}
	msg, ack := delivery("content.created", sample(t, "catalog.content.created.json"))

	c.handleMessage(context.Background(), msg)

	if !ack.acked || ack.nacked {
		t.Fatalf("acked = %v, nacked = %v, want the sample to be acked", ack.acked, ack.nacked)
	}
}
