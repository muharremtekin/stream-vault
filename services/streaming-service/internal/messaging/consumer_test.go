package messaging

import (
	"context"
	"encoding/json"
	"errors"
	"net"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/alicebob/miniredis/v2"
	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/redis/go-redis/v9"

	"github.com/streamvault/streaming-service/internal/amqpconn"
	"github.com/streamvault/streaming-service/internal/config"
)

type fakeAcknowledger struct {
	acked bool
}

func (a *fakeAcknowledger) Ack(uint64, bool) error        { a.acked = true; return nil }
func (a *fakeAcknowledger) Nack(uint64, bool, bool) error { return nil }
func (a *fakeAcknowledger) Reject(uint64, bool) error     { return nil }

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

// cachedResult handles one delivery and returns what ended up in Redis.
func cachedResult(t *testing.T, body []byte) map[string]any {
	t.Helper()
	mr := miniredis.RunT(t)
	c := &Consumer{redisClient: redis.NewClient(&redis.Options{Addr: mr.Addr()})}
	ack := &fakeAcknowledger{}

	c.handleResult(context.Background(), amqp.Delivery{Acknowledger: ack, Body: body})

	if !ack.acked {
		t.Fatal("message was not acked")
	}
	cached, err := mr.Get("stream-info:65f1c0a2b3d4e5f601234567")
	if err != nil {
		t.Fatalf("stream info not cached: %v", err)
	}
	var fields map[string]any
	if err := json.Unmarshal([]byte(cached), &fields); err != nil {
		t.Fatalf("cached value is not JSON: %v", err)
	}
	return fields
}

func assertFlatResult(t *testing.T, fields map[string]any, want map[string]any) {
	t.Helper()
	for name, value := range want {
		if fields[name] != value {
			t.Errorf("%s = %v, want %v", name, fields[name], value)
		}
	}
	outputs, _ := fields["outputs"].([]any)
	if len(outputs) != 1 {
		t.Fatalf("outputs = %v, want one entry", fields["outputs"])
	}
	if got := outputs[0].(map[string]any)["bitrate_kbps"]; got != float64(2800) {
		t.Errorf("bitrate_kbps = %v, want 2800", got)
	}
}

func TestHandleResult_EnvelopeSample_Decodes(t *testing.T) {
	fields := cachedResult(t, sample(t, "encoding.job.completed.json"))

	assertFlatResult(t, fields, map[string]any{
		"event_id":         "7b0f3d6e-4a51-4c7e-9a43-0d6c1f0c2b11",
		"event_type":       "encoding.job.completed",
		"source":           "encoding-service",
		"correlation_id":   "4bf92f3577b34da6a3ce929d0e0e4736",
		"job_id":           "e5a1b2c3-0d4e-4f5a-8b6c-7d8e9f0a1b2c",
		"content_id":       "65f1c0a2b3d4e5f601234567",
		"status":           "completed",
		"duration_seconds": float64(120),
		"completed_at":     "2026-12-30T10:15:30Z",
		"requested_by":     "0a7d5b0e-3f2c-4c55-8a1f-6c1b2f9e4d77",
	})
}

func TestHandleResult_LegacyFlat_Decodes(t *testing.T) {
	body := []byte(`{
		"event_id": "evt-1",
		"event_type": "encoding.job.completed",
		"timestamp": "2026-12-30T10:15:30Z",
		"source": "encoding-service",
		"correlation_id": "job-1",
		"job_id": "job-1",
		"content_id": "65f1c0a2b3d4e5f601234567",
		"status": "completed",
		"outputs": [{"quality": "720p", "width": 1280, "height": 720, "bitrate_kbps": 2800, "segment_count": 12, "playlist_path": "p"}],
		"duration_seconds": 120,
		"completed_at": "2026-12-30T10:15:30Z"
	}`)

	fields := cachedResult(t, body)

	assertFlatResult(t, fields, map[string]any{
		"event_id":         "evt-1",
		"event_type":       "encoding.job.completed",
		"correlation_id":   "job-1",
		"job_id":           "job-1",
		"duration_seconds": float64(120),
		"requested_by":     nil,
	})
}

func TestHandleResult_WithInvalidJson_DeadLetters(t *testing.T) {
	var got settlement

	(&Consumer{}).handleResult(context.Background(), amqp.Delivery{Acknowledger: &got, Body: []byte("{")})

	if want := (settlement{deadLetters: 1}); got != want {
		t.Fatalf("settlement = %+v, want %+v", got, want)
	}
}

// resultWithRedisDown handles a completed result while the first failures dials to Redis fail.
func resultWithRedisDown(t *testing.T, failures int) settlement {
	t.Helper()
	delays := retryDelays
	retryDelays = []time.Duration{time.Millisecond}
	t.Cleanup(func() { retryDelays = delays })

	mr := miniredis.RunT(t)
	c := &Consumer{redisClient: redis.NewClient(&redis.Options{
		MaxRetries:    -1,
		DialerRetries: 1,
		Dialer: func(ctx context.Context, _, _ string) (net.Conn, error) {
			if failures > 0 {
				failures--
				return nil, errors.New("redis is down")
			}
			return (&net.Dialer{}).DialContext(ctx, "tcp", mr.Addr())
		},
	})}
	var got settlement
	c.handleResult(context.Background(), amqp.Delivery{
		Acknowledger: &got,
		Body:         sample(t, "encoding.job.completed.json"),
	})
	return got
}

func TestHandleResult_WhenRedisFailsOnce_RetriesAndAcks(t *testing.T) {
	if got, want := resultWithRedisDown(t, 1), (settlement{acks: 1}); got != want {
		t.Fatalf("settlement = %+v, want %+v", got, want)
	}
}

func TestHandleResult_WhenRedisStaysDown_DeadLetters(t *testing.T) {
	if got, want := resultWithRedisDown(t, 100), (settlement{deadLetters: 1}); got != want {
		t.Fatalf("settlement = %+v, want %+v", got, want)
	}
}

func TestStop_WithoutConnection_EndsStart(t *testing.T) {
	c := NewConsumer(&amqpconn.Conn{}, config.RabbitMQConfig{}, nil)
	ended := make(chan struct{})
	go func() {
		c.Start(context.Background())
		close(ended)
	}()

	c.Stop()

	select {
	case <-ended:
	case <-time.After(5 * time.Second):
		t.Fatal("Start did not end after Stop")
	}
}
