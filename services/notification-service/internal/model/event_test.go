package model

import (
	"encoding/json"
	"os"
	"path/filepath"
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
