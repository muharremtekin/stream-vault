package dispatcher

import (
	"errors"
	"fmt"
	"net/smtp"
	"net/textproto"
	"strings"

	"github.com/rs/zerolog/log"
)

// EmailSender sends email notifications via SMTP (Mailpit for development).
type EmailSender struct {
	host string
	port int
	from string
}

// NewEmailSender creates a new EmailSender.
func NewEmailSender(host string, port int, from string) *EmailSender {
	return &EmailSender{
		host: host,
		port: port,
		from: from,
	}
}

// Send sends an HTML email. Returns an error if the send fails.
func (s *EmailSender) Send(to, subject, htmlBody string) error {
	// A line break would let the value add headers of its own.
	if strings.ContainsAny(to+subject, "\r\n") {
		log.Error().Msg("refusing e-mail with a line break in the recipient or subject")
		return errors.New("line break in e-mail recipient or subject")
	}

	addr := fmt.Sprintf("%s:%d", s.host, s.port)
	headers := fmt.Sprintf("From: %s\r\nTo: %s\r\nSubject: %s\r\nMIME-Version: 1.0\r\nContent-Type: text/html; charset=UTF-8\r\n\r\n",
		s.from, to, subject)
	msg := []byte(headers + htmlBody)

	if err := smtp.SendMail(addr, nil, s.from, []string{to}, msg); err != nil {
		err = withoutReplyText(err)
		log.Error().Err(err).Str("subject", subject).Msg("failed to send email")
		return fmt.Errorf("sending email: %w", err)
	}

	log.Info().Str("subject", subject).Msg("email sent")
	return nil
}

// withoutReplyText drops what the SMTP server said, because servers often quote
// the recipient address in their replies.
func withoutReplyText(err error) error {
	var reply *textproto.Error
	if errors.As(err, &reply) {
		return fmt.Errorf("smtp server replied with code %d", reply.Code)
	}
	var malformed textproto.ProtocolError
	if errors.As(err, &malformed) {
		return errors.New("smtp server sent a malformed reply")
	}
	return err
}
