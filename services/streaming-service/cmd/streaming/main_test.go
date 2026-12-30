package main

import (
	"context"
	"io"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/streamvault/streaming-service/internal/config"
	"github.com/streamvault/streaming-service/internal/messaging"
	"github.com/streamvault/streaming-service/internal/storage"
)

type discardStorage struct{ storage.Storage }

func (discardStorage) Upload(_ context.Context, _, _ string, r io.Reader, _ int64, _ string) error {
	_, err := io.Copy(io.Discard, r)
	return err
}

type discardPublisher struct{ messaging.Publisher }

func (discardPublisher) PublishEncodingJob(context.Context, messaging.EncodingJob) error { return nil }

// The upload goes through the real middleware chain: a ResponseWriter wrapper
// without Unwrap would keep the short server timeouts and cut the upload.
func TestUpload_WithSlowBody_Succeeds(t *testing.T) {
	const serverTimeout = 100 * time.Millisecond
	cfg := &config.Config{
		Server: config.ServerConfig{ReadTimeout: serverTimeout, WriteTimeout: serverTimeout},
		Upload: config.UploadConfig{Timeout: time.Minute, MaxFileSize: 1024, AllowedTypes: []string{"video/mp4"}},
	}
	srv := httptest.NewUnstartedServer(nil)
	srv.Config = newHTTPServer(cfg.Server, buildHTTPRouter(cfg, discardStorage{}, discardPublisher{}, nil, nil, nil, nil))
	srv.Start()
	defer srv.Close()

	body, client := io.Pipe()
	go func() {
		io.WriteString(client, "--b\r\nContent-Disposition: form-data; name=\"content_id\"\r\n\r\nmovie-1\r\n"+
			"--b\r\nContent-Disposition: form-data; name=\"file\"; filename=\"v.mp4\"\r\nContent-Type: video/mp4\r\n\r\nfirst half")
		time.Sleep(3 * serverTimeout)
		io.WriteString(client, "second half\r\n--b--\r\n")
		client.Close()
	}()
	req, err := http.NewRequest(http.MethodPost, srv.URL+"/api/stream/upload", body)
	if err != nil {
		t.Fatal(err)
	}
	req.Header.Set("Content-Type", "multipart/form-data; boundary=b")
	req.Header.Set("X-User-Id", "admin-1")
	req.Header.Set("X-User-Role", "Admin")

	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatalf("upload was cut: %v", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusAccepted {
		answer, _ := io.ReadAll(resp.Body)
		t.Fatalf("status = %d, want 202: %s", resp.StatusCode, answer)
	}
}
