package model

import (
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
	"time"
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
		ID:              "65f1c0a2b3d4e5f601234567",
		Title:           "Interstellar",
		OriginalTitle:   "Interstellar",
		Description:     "A team travels through a wormhole to find a new home for humanity.",
		ContentType:     "movie",
		Genres:          []string{"SciFi", "Drama"},
		Tags:            []string{"space", "time"},
		CastNames:       []string{"Matthew McConaughey", "Anne Hathaway"},
		Director:        "Christopher Nolan",
		ReleaseYear:     2014,
		MaturityRating:  "PG13",
		ThumbnailURL:    "https://cdn.example.com/interstellar/thumb.jpg",
		BannerURL:       "https://cdn.example.com/interstellar/banner.jpg",
		DurationSeconds: 10140,
	}
	if !reflect.DeepEqual(got, want) {
		t.Errorf("got %+v, want %+v", got, want)
	}
}

func TestContentUpdateData_CatalogSample_DecodesAllFields(t *testing.T) {
	var got ContentUpdateData
	decodeSample(t, "catalog.content.updated.json", &got)

	if got.ID != "65f1c0a2b3d4e5f601234567" || got.ContentType != "series" {
		t.Errorf("got id %q and type %q", got.ID, got.ContentType)
	}

	want := map[string]interface{}{
		"updated_at":    time.Date(2026, 12, 30, 10, 15, 30, 0, time.UTC),
		"video_status":  "Ready",
		"season_count":  2,
		"episode_count": 14,
	}
	if fields := got.ToPartialDocument(); !reflect.DeepEqual(fields, want) {
		t.Errorf("got %v, want %v", fields, want)
	}
}
