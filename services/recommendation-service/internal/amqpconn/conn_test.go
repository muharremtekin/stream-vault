package amqpconn

import (
	"errors"
	"net"
	"testing"
	"time"

	amqp "github.com/rabbitmq/amqp091-go"
)

// brokerThatHangsUp accepts connections and closes them at once.
func brokerThatHangsUp(t *testing.T) (url string, dials <-chan struct{}) {
	t.Helper()

	lis, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listening: %v", err)
	}
	t.Cleanup(func() { _ = lis.Close() })

	accepted := make(chan struct{}, 10)
	go func() {
		for {
			conn, err := lis.Accept()
			if err != nil {
				return
			}
			_ = conn.Close()
			accepted <- struct{}{}
		}
	}()
	return "amqp://" + lis.Addr().String(), accepted
}

func TestChannel_BeforeDial_ReturnsErrClosed(t *testing.T) {
	url, _ := brokerThatHangsUp(t)
	c := Open(url)
	defer c.Close()

	if _, err := c.Channel(); !errors.Is(err, amqp.ErrClosed) {
		t.Fatalf("Channel() error = %v, want %v", err, amqp.ErrClosed)
	}
	if !c.IsClosed() {
		t.Fatal("IsClosed() = false without a connection")
	}
}

func TestOpen_WhenDialFails_DialsAgain(t *testing.T) {
	url, dials := brokerThatHangsUp(t)
	c := Open(url)
	defer c.Close()

	for i := range 2 {
		select {
		case <-dials:
		case <-time.After(5 * time.Second):
			t.Fatalf("dial %d did not happen", i+1)
		}
	}
}
