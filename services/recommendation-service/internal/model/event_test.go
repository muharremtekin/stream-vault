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
	dir, err := os.Getwd()
	if err != nil {
		t.Fatalf("working directory: %v", err)
	}
	for ; dir != filepath.Dir(dir); dir = filepath.Dir(dir) {
		if b, err := os.ReadFile(filepath.Join(dir, "proto", "events", name)); err == nil {
			return b
		}
	}
	t.Fatalf("sample %s not found", name)
	return nil
}

func decodeSample(t *testing.T, name string, data interface{}) {
	t.Helper()
	var event Event
	if err := json.Unmarshal(sample(t, name), &event); err != nil {
		t.Fatalf("decoding envelope: %v", err)
	}
	if err := json.Unmarshal(event.Data, data); err != nil {
		t.Fatalf("decoding data: %v", err)
	}
}

func TestContentEventData_CatalogSample_DecodesAllFields(t *testing.T) {
	var got ContentEventData
	decodeSample(t, "catalog.content.created.json", &got)

	want := ContentEventData{
		ID:           "65f1c0a2b3d4e5f601234567",
		Title:        "Interstellar",
		ContentType:  "movie",
		Genres:       []string{"SciFi", "Drama"},
		Tags:         []string{"space", "time"},
		Director:     "Christopher Nolan",
		ReleaseYear:  2014,
		ThumbnailURL: "https://cdn.example.com/interstellar/thumb.jpg",
	}
	if !reflect.DeepEqual(got, want) {
		t.Errorf("got %+v, want %+v", got, want)
	}
}
