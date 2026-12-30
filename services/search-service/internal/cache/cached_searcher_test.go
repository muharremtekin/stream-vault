package cache

import (
	"context"
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/redis/go-redis/v9"

	"github.com/streamvault/search-service/internal/config"
	"github.com/streamvault/search-service/internal/elasticsearch"
	"github.com/streamvault/search-service/internal/model"
)

// memoryRedis answers GET and SET from a map, so no Redis server is needed.
type memoryRedis map[string]string

func (m memoryRedis) DialHook(redis.DialHook) redis.DialHook {
	return func(context.Context, string, string) (net.Conn, error) {
		return nil, fmt.Errorf("the test must not dial redis")
	}
}

func (m memoryRedis) ProcessHook(redis.ProcessHook) redis.ProcessHook {
	return func(_ context.Context, cmd redis.Cmder) error {
		args := cmd.Args()
		switch c := cmd.(type) {
		case *redis.StringCmd: // GET
			value, ok := m[args[1].(string)]
			if !ok {
				c.SetErr(redis.Nil)
				return redis.Nil
			}
			c.SetVal(value)
		case *redis.StatusCmd: // SET
			m[args[1].(string)] = string(args[2].([]byte))
		}
		return nil
	}
}

func (m memoryRedis) ProcessPipelineHook(redis.ProcessPipelineHook) redis.ProcessPipelineHook {
	return func(context.Context, []redis.Cmder) error { return nil }
}

// index is an Elasticsearch stand-in with zero or one document. It counts the searches.
type index struct {
	filled   bool
	searches int
}

func (i *index) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("X-Elastic-Product", "Elasticsearch")
	w.Header().Set("Content-Type", "application/json")
	if !strings.HasSuffix(r.URL.Path, "/_search") {
		return
	}
	i.searches++
	if !i.filled {
		fmt.Fprint(w, `{"hits":{"total":{"value":0},"hits":[]}}`)
		return
	}
	fmt.Fprint(w, `{"hits":{"total":{"value":1},"hits":[{"_id":"movie-1","_source":{"id":"movie-1","title":"New Movie"}}]}}`)
}

func newCachedSearcher(t *testing.T, es *index) *CachedSearcher {
	t.Helper()
	server := httptest.NewServer(es)
	t.Cleanup(server.Close)

	client, err := elasticsearch.NewClient(config.ElasticsearchConfig{URL: server.URL, IndexName: "content"})
	if err != nil {
		t.Fatalf("creating client: %v", err)
	}

	rdb := redis.NewClient(&redis.Options{})
	rdb.AddHook(memoryRedis{})
	t.Cleanup(func() { _ = rdb.Close() })

	return NewCachedSearcher(elasticsearch.NewSearcher(client), NewCache(rdb))
}

func TestCachedSearcher_FindsContentIndexedAfterAnEmptySearch(t *testing.T) {
	es := &index{}
	searcher := newCachedSearcher(t, es)
	ctx := context.Background()

	total := func() int64 {
		t.Helper()
		resp, err := searcher.Search(ctx, model.SearchRequest{Query: "New Movie", Page: 1, PageSize: 20})
		if err != nil {
			t.Fatalf("search: %v", err)
		}
		return resp.TotalCount
	}
	suggestions := func() int {
		t.Helper()
		resp, err := searcher.Autocomplete(ctx, model.AutocompleteRequest{Query: "New", Limit: 5})
		if err != nil {
			t.Fatalf("autocomplete: %v", err)
		}
		return len(resp.Suggestions)
	}

	if total() != 0 || suggestions() != 0 {
		t.Fatal("the index is empty, nothing should be found")
	}

	es.filled = true
	if got := total(); got != 1 {
		t.Errorf("search found %d items after indexing, want 1", got)
	}
	if got := suggestions(); got != 1 {
		t.Errorf("autocomplete gave %d suggestions after indexing, want 1", got)
	}

	// Results that hold something still come from the cache.
	before := es.searches
	if total() != 1 || suggestions() != 1 {
		t.Error("the cached answers should hold the movie")
	}
	if es.searches != before {
		t.Errorf("elasticsearch was asked %d more times, want 0", es.searches-before)
	}
}
