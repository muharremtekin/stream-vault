// Package userclient asks user-service about notification recipients.
package userclient

import (
	"context"
	"fmt"
	"time"

	"google.golang.org/grpc"
	"google.golang.org/grpc/credentials/insecure"

	userv1 "github.com/streamvault/notification-service/proto/user/v1"
)

const requestTimeout = 2 * time.Second

// Client is a gRPC client for user-service.
type Client struct {
	conn  *grpc.ClientConn
	users userv1.UserServiceClient
}

// New creates a client. It connects on the first call, so user-service does not
// have to be running yet.
func New(address string) (*Client, error) {
	conn, err := grpc.NewClient(address, grpc.WithTransportCredentials(insecure.NewCredentials()))
	if err != nil {
		return nil, fmt.Errorf("creating user-service client: %w", err)
	}
	return &Client{conn: conn, users: userv1.NewUserServiceClient(conn)}, nil
}

// Email returns the registered e-mail address of a user.
func (c *Client) Email(ctx context.Context, userID string) (string, error) {
	ctx, cancel := context.WithTimeout(ctx, requestTimeout)
	defer cancel()

	user, err := c.users.GetUser(ctx, &userv1.GetUserRequest{UserId: userID})
	if err != nil {
		return "", fmt.Errorf("getting user %q: %w", userID, err)
	}
	return user.GetEmail(), nil
}

// Close closes the connection to user-service.
func (c *Client) Close() error {
	return c.conn.Close()
}
