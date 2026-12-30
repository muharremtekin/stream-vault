package consumer

import (
	"context"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"path"
	"path/filepath"
	"reflect"
	"testing"

	amqp "github.com/rabbitmq/amqp091-go"
	"github.com/redis/go-redis/v9"

	"github.com/streamvault/search-service/internal/config"
	"github.com/streamvault/search-service/internal/elasticsearch"
	"github.com/streamvault/search-service/internal/trending"
)

const sampleID = "65f1c0a2b3d4e5f601234567"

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

// fakeES mimics the part of the _update API the indexer relies on.
type fakeES struct {
	docs   map[string]map[string]interface{}
	writes int
}

func (f *fakeES) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	f.writes++
	w.Header().Set("X-Elastic-Product", "Elasticsearch")
	w.Header().Set("Content-Type", "application/json")

	var req struct {
		Doc    map[string]interface{} `json:"doc"`
		Upsert map[string]interface{} `json:"upsert"`
	}
	body, err := io.ReadAll(r.Body)
	if err != nil || json.Unmarshal(body, &req) != nil || path.Base(path.Dir(r.URL.Path)) != "_update" {
		w.WriteHeader(http.StatusBadRequest)
		return
	}

	id := path.Base(r.URL.Path)
	doc, ok := f.docs[id]
	switch {
	case ok:
		for k, v := range req.Doc {
			doc[k] = v
		}
	case req.Upsert != nil:
		f.docs[id] = req.Upsert
	default:
		w.WriteHeader(http.StatusNotFound)
		return
	}
	w.Write([]byte(`{}`))
}

type fakeAck struct {
	acked, nacked, requeued bool
}

func (a *fakeAck) Ack(uint64, bool) error { a.acked = true; return nil }

func (a *fakeAck) Nack(_ uint64, _ bool, requeue bool) error {
	a.nacked, a.requeued = true, requeue
	return nil
}

func (a *fakeAck) Reject(uint64, bool) error { return nil }

func newTestConsumer(t *testing.T) (*CatalogConsumer, *fakeES) {
	t.Helper()
	es := &fakeES{docs: map[string]map[string]interface{}{}}
	srv := httptest.NewServer(es)
	t.Cleanup(srv.Close)

	client, err := elasticsearch.NewClient(config.ElasticsearchConfig{URL: srv.URL, IndexName: "streamvault-content"})
	if err != nil {
		t.Fatalf("creating client: %v", err)
	}
	// Trending metadata is best effort, so an unreachable Redis is enough here.
	rdb := redis.NewClient(&redis.Options{Addr: "127.0.0.1:0", MaxRetries: -1})
	t.Cleanup(func() { rdb.Close() })

	return &CatalogConsumer{indexer: elasticsearch.NewIndexer(client), trendingSvc: trending.NewService(rdb)}, es
}

func deliver(c *CatalogConsumer, body []byte) *fakeAck {
	ack := &fakeAck{}
	c.handleMessage(context.Background(), amqp.Delivery{Acknowledger: ack, Body: body})
	return ack
}

func existingDoc() map[string]interface{} {
	return map[string]interface{}{
		"title":          "Interstellar",
		"view_count":     float64(7),
		"video_status":   "Ready",
		"average_rating": 8.5,
		"rating_count":   float64(12),
		"created_at":     "2020-01-01T00:00:00Z",
	}
}

func TestContentUpdate_VideoStatusOnly_KeepsOtherFields(t *testing.T) {
	c, es := newTestConsumer(t)
	es.docs[sampleID] = existingDoc()

	ack := deliver(c, []byte(`{"eventType":"catalog.content.updated","data":{"contentId":"`+sampleID+
		`","contentType":"movie","videoStatus":"Error","updatedAt":"2026-12-30T10:15:30.1234567Z"}}`))

	want := existingDoc()
	want["video_status"] = "Error"
	want["updated_at"] = "2026-12-30T10:15:30.1234567Z"
	if !ack.acked {
		t.Error("message was not acked")
	}
	if !reflect.DeepEqual(es.docs[sampleID], want) {
		t.Errorf("got %v, want %v", es.docs[sampleID], want)
	}
}

func TestContentUpdate_MissingDocument_AckedWithoutCreating(t *testing.T) {
	c, es := newTestConsumer(t)

	ack := deliver(c, sample(t, "catalog.content.updated.json"))

	if !ack.acked || len(es.docs) != 0 {
		t.Errorf("acked=%v, documents=%d", ack.acked, len(es.docs))
	}
}

func TestContentUpdate_Episode_AckedWithoutWrite(t *testing.T) {
	c, es := newTestConsumer(t)

	ack := deliver(c, []byte(`{"eventType":"catalog.content.updated","data":{"contentId":"`+sampleID+
		`","contentType":"episode","videoStatus":"Ready"}}`))

	if !ack.acked || es.writes != 0 {
		t.Errorf("acked=%v, writes=%d", ack.acked, es.writes)
	}
}

func TestContentCreated_NewContent_IndexesFullDocument(t *testing.T) {
	c, es := newTestConsumer(t)

	ack := deliver(c, sample(t, "catalog.content.created.json"))

	doc := es.docs[sampleID]
	if !ack.acked || doc["title"] != "Interstellar" || doc["view_count"] != float64(0) || doc["created_at"] == nil {
		t.Errorf("acked=%v, got %v", ack.acked, doc)
	}
}

func TestContentCreated_Redelivered_KeepsFieldsOwnedByOtherEvents(t *testing.T) {
	c, es := newTestConsumer(t)
	es.docs[sampleID] = existingDoc()

	ack := deliver(c, sample(t, "catalog.content.created.json"))

	if !ack.acked {
		t.Error("message was not acked")
	}
	doc := es.docs[sampleID]
	for field, want := range existingDoc() {
		if doc[field] != want {
			t.Errorf("%s: got %v, want %v", field, doc[field], want)
		}
	}
	if doc["director"] != "Christopher Nolan" {
		t.Errorf("director: got %v", doc["director"])
	}
}

func TestCatalogEvent_EmptyContentID_DeadLettered(t *testing.T) {
	for _, eventType := range []string{"catalog.content.created", "catalog.content.updated", "catalog.content.deleted"} {
		t.Run(eventType, func(t *testing.T) {
			c, es := newTestConsumer(t)

			ack := deliver(c, []byte(`{"eventType":"`+eventType+`","data":{"id":"`+sampleID+`"}}`))

			if !ack.nacked || ack.requeued || es.writes != 0 {
				t.Errorf("nacked=%v requeued=%v writes=%d", ack.nacked, ack.requeued, es.writes)
			}
		})
	}
}

func TestIncrementViewCount_MissingDocument_SucceedsWithoutCreating(t *testing.T) {
	c, es := newTestConsumer(t)

	if err := c.indexer.IncrementViewCount(context.Background(), sampleID); err != nil {
		t.Fatalf("unexpected error: %v", err)
	}
	if len(es.docs) != 0 {
		t.Errorf("documents=%d, want 0", len(es.docs))
	}
}

func TestWatchEvent_EmptyContentID_DeadLettered(t *testing.T) {
	ack := &fakeAck{}

	(&WatchConsumer{}).handleMessage(context.Background(), amqp.Delivery{
		Acknowledger: ack,
		Body:         []byte(`{"eventType":"streaming.watch.completed","data":{"userId":"u1"}}`),
	})

	if !ack.nacked || ack.requeued {
		t.Errorf("nacked=%v requeued=%v", ack.nacked, ack.requeued)
	}
}
