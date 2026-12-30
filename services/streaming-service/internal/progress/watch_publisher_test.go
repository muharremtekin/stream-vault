package progress

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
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
	err    error
}

func (p *capturingPublisher) PublishWatchCompleted(_ context.Context, event messaging.WatchCompletedEvent) error {
	p.events = append(p.events, event)
	return p.err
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

func TestPublishWatchCompleted_WhenPublishFails_TriesAgainUnlessItTimedOut(t *testing.T) {
	for name, tc := range map[string]struct {
		err  error
		want int
	}{
		"published":      {nil, 1},
		"broker is away": {errors.New("connection closed"), 2},
		"timed out":      {fmt.Errorf("waiting for confirm: %w", context.DeadlineExceeded), 1},
	} {
		t.Run(name, func(t *testing.T) {
			client := redis.NewClient(&redis.Options{Addr: miniredis.RunT(t).Addr()})
			publisher := &capturingPublisher{err: tc.err}
			watch := NewWatchCompletedPublisher(publisher, client, time.Hour)

			for range 2 {
				if err := watch.PublishWatchCompleted(context.Background(), "user-1", "movie-1", 94.5); err != nil && !errors.Is(err, tc.err) {
					t.Fatalf("unexpected error: %v", err)
				}
			}

			if len(publisher.events) != tc.want {
				t.Errorf("published %d times, want %d", len(publisher.events), tc.want)
			}
		})
	}
}
