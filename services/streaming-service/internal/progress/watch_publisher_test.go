package progress

import (
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
	"time"

	"github.com/alicebob/miniredis/v2"
	"github.com/redis/go-redis/v9"

	"github.com/streamvault/streaming-service/internal/messaging"
)

type capturingPublisher struct {
	messaging.Publisher
	events []messaging.WatchCompletedEvent
}

func (p *capturingPublisher) PublishWatchCompleted(_ context.Context, event messaging.WatchCompletedEvent) error {
	p.events = append(p.events, event)
	return nil
}

func sample(t *testing.T, name string) []byte {
	dir, _ := os.Getwd()
	for ; dir != filepath.Dir(dir); dir = filepath.Dir(dir) {
		if b, err := os.ReadFile(filepath.Join(dir, "proto", "events", name)); err == nil {
			return b
		}
	}
	t.Fatalf("sample %s not found", name)
	return nil
}

// shape replaces every value with its JSON type, keeping the field names.
func shape(v any) any {
	object, ok := v.(map[string]any)
	if !ok {
		return reflect.TypeOf(v).String()
	}
	out := make(map[string]any, len(object))
	for name, value := range object {
		out[name] = shape(value)
	}
	return out
}

func TestPublishWatchCompleted_ValidInput_MatchesSample(t *testing.T) {
	mr := miniredis.RunT(t)
	client := redis.NewClient(&redis.Options{Addr: mr.Addr()})
	publisher := &capturingPublisher{}

	err := NewWatchCompletedPublisher(publisher, client, time.Hour).
		PublishWatchCompleted(context.Background(), "user-1", "movie-1", 94.5)

	if err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if len(publisher.events) != 1 {
		t.Fatalf("published %d events, want 1", len(publisher.events))
	}
	body, err := json.Marshal(publisher.events[0])
	if err != nil {
		t.Fatal(err)
	}
	var got, want map[string]any
	if err := json.Unmarshal(body, &got); err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(sample(t, "streaming.watch.completed.json"), &want); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(shape(got), shape(want)) {
		t.Errorf("payload shape = %v, want %v", shape(got), shape(want))
	}
	for _, name := range []string{"eventType", "source"} {
		if got[name] != want[name] {
			t.Errorf("%s = %v, want %v", name, got[name], want[name])
		}
	}
}
