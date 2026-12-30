package model

import (
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
)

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

func TestContentEventData_CatalogSample_DecodesAllFields(t *testing.T) {
	var event Event
	if err := json.Unmarshal(sample(t, "catalog.content.created.json"), &event); err != nil {
		t.Fatalf("decoding envelope: %v", err)
	}
	var data ContentCreatedData
	if err := json.Unmarshal(event.Data, &data); err != nil {
		t.Fatalf("decoding data: %v", err)
	}

	if data.ContentID == "" || data.ContentType == "" || data.Title == "" || len(data.Genres) == 0 ||
		data.ReleaseYear == 0 || data.Director == "" || len(data.Tags) == 0 {
		t.Fatalf("fields missing after decoding: %+v", data)
	}
}

func TestSubscriptionData_Sample_Decodes(t *testing.T) {
	decode := func(name string, data any) {
		t.Helper()

		_, payload, err := Unwrap(sample(t, name))
		if err != nil {
			t.Fatalf("unwrapping %s: %v", name, err)
		}
		if err := json.Unmarshal(payload, data); err != nil {
			t.Fatalf("decoding %s: %v", name, err)
		}
		for i, value := 0, reflect.ValueOf(data).Elem(); i < value.NumField(); i++ {
			if value.Field(i).IsZero() {
				t.Errorf("%s: %s is empty", name, value.Type().Field(i).Name)
			}
		}
	}

	decode("subscription.subscription.created.json", &SubscriptionCreatedData{})
	decode("subscription.subscription.cancelled.json", &SubscriptionCancelledData{})
	decode("subscription.plan.changed.json", &PlanChangedData{})
	decode("subscription.subscription.expired.json", &SubscriptionExpiredData{})
}
