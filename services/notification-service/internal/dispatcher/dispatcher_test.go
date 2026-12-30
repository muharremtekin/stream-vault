package dispatcher

import (
	"bufio"
	"bytes"
	"context"
	"net"
	"strconv"
	"strings"
	"testing"

	"github.com/rs/zerolog"
	"github.com/rs/zerolog/log"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/status"

	"github.com/streamvault/notification-service/internal/store"
	ws "github.com/streamvault/notification-service/internal/websocket"
)

const testAddress = "viewer@example.com"

type fakeNotificationStore struct{ store.NotificationStore }

func (fakeNotificationStore) Create(context.Context, *store.Notification) error { return nil }

type fakePreferencesStore struct {
	store.PreferencesStore
	prefs *store.NotificationPreferences
}

func (s fakePreferencesStore) Get(context.Context, string) (*store.NotificationPreferences, error) {
	return s.prefs, nil
}

type fakeResolver struct {
	address string
	err     error
	calls   int
}

func (r *fakeResolver) Email(context.Context, string) (string, error) {
	r.calls++
	return r.address, r.err
}

// startSMTP runs a minimal SMTP server that answers RCPT with the given reply.
// The returned channel yields the recipient lines it received.
func startSMTP(t *testing.T, rcptReply string) (*EmailSender, <-chan string) {
	t.Helper()

	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listening: %v", err)
	}
	t.Cleanup(func() { listener.Close() })
	recipients := make(chan string, 1)

	go func() {
		conn, err := listener.Accept()
		if err != nil {
			return
		}
		defer conn.Close()

		reply := func(line string) { conn.Write([]byte(line + "\r\n")) }
		reply("220 test")
		inData := false
		for scanner := bufio.NewScanner(conn); scanner.Scan(); {
			line := scanner.Text()
			switch {
			case inData:
				if line == "." {
					inData = false
					reply("250 ok")
				}
			case strings.HasPrefix(line, "RCPT"):
				recipients <- line
				reply(rcptReply)
			case line == "DATA":
				inData = true
				reply("354 go on")
			case line == "QUIT":
				reply("221 bye")
				return
			default:
				reply("250 ok")
			}
		}
	}()

	host, port, _ := net.SplitHostPort(listener.Addr().String())
	number, _ := strconv.Atoi(port)
	return NewEmailSender(host, number, "noreply@example.com"), recipients
}

func captureLogs(t *testing.T) *bytes.Buffer {
	t.Helper()

	var logs bytes.Buffer
	previous := log.Logger
	log.Logger = zerolog.New(&logs)
	t.Cleanup(func() { log.Logger = previous })
	return &logs
}

// dispatch sends one e-mail and in-app notification and returns the status of
// each channel.
func dispatch(t *testing.T, sender *EmailSender, resolver *fakeResolver, prefs *store.NotificationPreferences, emailBody string) (string, string) {
	t.Helper()

	d := NewDispatcher(fakeNotificationStore{}, fakePreferencesStore{prefs: prefs}, sender, nil,
		NewInAppSender(ws.NewHub(1)), resolver)
	n := d.Dispatch(context.Background(), &DispatchRequest{
		UserID:        "user-1",
		Category:      "subscription",
		Channels:      []string{"email", "inapp"},
		EmailSubject:  "Subject",
		EmailHTMLBody: emailBody,
	})
	if err := d.Save(context.Background(), n); err != nil {
		t.Fatalf("Save: %v", err)
	}
	return n.Channels[0].Status, n.Channels[1].Status
}

func TestDispatch_ResolvedAddress_SendsToIt(t *testing.T) {
	sender, recipients := startSMTP(t, "250 ok")
	logs := captureLogs(t)

	email, inApp := dispatch(t, sender, &fakeResolver{address: testAddress}, nil, "<p>hi</p>")

	if email != "sent" || inApp != "sent" {
		t.Fatalf("email = %q, inapp = %q", email, inApp)
	}
	if got := <-recipients; !strings.Contains(got, "<"+testAddress+">") {
		t.Fatalf("recipient line = %q", got)
	}
	if strings.Contains(logs.String(), testAddress) {
		t.Fatalf("address logged: %s", logs)
	}
}

func TestDispatch_ResolverFails_StillDeliversInApp(t *testing.T) {
	sender, _ := startSMTP(t, "250 ok")
	resolver := &fakeResolver{err: status.Error(codes.Unavailable, "down")}

	email, inApp := dispatch(t, sender, resolver, nil, "<p>hi</p>")

	if email != "failed" || inApp != "sent" {
		t.Fatalf("email = %q, inapp = %q", email, inApp)
	}
}

func TestDispatch_UnknownUser_SkipsEmail(t *testing.T) {
	for _, code := range []codes.Code{codes.NotFound, codes.InvalidArgument} {
		sender, _ := startSMTP(t, "250 ok")
		resolver := &fakeResolver{err: status.Error(code, "no")}

		email, inApp := dispatch(t, sender, resolver, nil, "<p>hi</p>")

		if email != "skipped" || inApp != "sent" {
			t.Errorf("%v: email = %q, inapp = %q", code, email, inApp)
		}
	}
}

func TestDispatch_NoEmailToSend_DoesNotResolve(t *testing.T) {
	disabled := store.DefaultPreferences("user-1")
	disabled.Email.Enabled = false

	for name, test := range map[string]struct {
		prefs *store.NotificationPreferences
		body  string
	}{
		"channel disabled": {prefs: disabled, body: "<p>hi</p>"},
		"empty body":       {},
	} {
		sender, _ := startSMTP(t, "250 ok")
		resolver := &fakeResolver{address: testAddress}

		email, _ := dispatch(t, sender, resolver, test.prefs, test.body)

		if email != "skipped" || resolver.calls != 0 {
			t.Errorf("%s: email = %q, lookups = %d", name, email, resolver.calls)
		}
	}
}

func TestSend_ServerQuotesAddress_KeepsItOutOfLogsAndError(t *testing.T) {
	sender, _ := startSMTP(t, "550 5.1.1 <"+testAddress+">: recipient rejected")
	logs := captureLogs(t)

	err := sender.Send(testAddress, "Subject", "<p>hi</p>")

	if err == nil || !strings.Contains(err.Error(), "550") {
		t.Fatalf("error = %v, want the reply code", err)
	}
	if strings.Contains(err.Error()+logs.String(), testAddress) {
		t.Fatalf("address leaked: %v / %s", err, logs)
	}
}

func TestSend_LineBreakInHeaderValue_IsRefused(t *testing.T) {
	for name, values := range map[string][2]string{
		"subject":   {testAddress, "Subject\r\nBcc: other@example.com"},
		"recipient": {testAddress + "\nBcc: other@example.com", "Subject"},
	} {
		sender, recipients := startSMTP(t, "250 ok")

		if err := sender.Send(values[0], values[1], "<p>hi</p>"); err == nil {
			t.Errorf("%s: expected an error", name)
		}
		if len(recipients) != 0 {
			t.Errorf("%s: the message reached the server", name)
		}
	}
}
