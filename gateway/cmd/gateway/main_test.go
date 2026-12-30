package main

import (
	"bytes"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/http/httputil"
	"net/url"
	"strings"
	"testing"
	"time"
)

// Many HTTP clients hide the second answer, so this test reads the raw connection.
func TestServerHandler_WhenUpstreamAnswersEarly_SendsOneResponseAndCloses(t *testing.T) {
	upstream := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusRequestEntityTooLarge)
	}))
	defer upstream.Close()
	target, err := url.Parse(upstream.URL)
	if err != nil {
		t.Fatal(err)
	}
	gateway := httptest.NewServer(newServerHandler(httputil.NewSingleHostReverseProxy(target)))
	defer gateway.Close()

	conn, err := net.Dial("tcp", gateway.Listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	if err := conn.SetDeadline(time.Now().Add(10 * time.Second)); err != nil {
		t.Fatal(err)
	}

	const size = 4 << 20
	go func() {
		fmt.Fprintf(conn, "POST / HTTP/1.1\r\nHost: gateway\r\nContent-Length: %d\r\n\r\n", size)
		_, _ = conn.Write(bytes.Repeat([]byte("upload\n"), size/7+1)[:size])
	}()
	// A reset after the answer is fine here, what was read before it counts.
	answer, _ := io.ReadAll(conn)

	if n := strings.Count(string(answer), "HTTP/1.1 "); n != 1 || !strings.HasPrefix(string(answer), "HTTP/1.1 413") {
		t.Errorf("want one 413 response, got %d:\n%s", n, answer)
	}
	if !strings.Contains(string(answer), "Connection: close") {
		t.Errorf("the connection stays open:\n%s", answer)
	}
}
