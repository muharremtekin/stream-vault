package userclient

import (
	"context"
	"net"
	"testing"

	"google.golang.org/grpc"
	"google.golang.org/grpc/codes"
	"google.golang.org/grpc/status"

	userv1 "github.com/streamvault/notification-service/proto/user/v1"
)

type fakeUsers struct {
	userv1.UnimplementedUserServiceServer
}

func (fakeUsers) GetUser(_ context.Context, req *userv1.GetUserRequest) (*userv1.GetUserResponse, error) {
	if req.GetUserId() != "known" {
		return nil, status.Error(codes.NotFound, "no such user")
	}
	return &userv1.GetUserResponse{Id: "known", Email: "viewer@example.com"}, nil
}

func TestEmail_AgainstServer_ReturnsAddressOrStatus(t *testing.T) {
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listening: %v", err)
	}
	server := grpc.NewServer()
	userv1.RegisterUserServiceServer(server, fakeUsers{})
	go server.Serve(listener)
	defer server.Stop()

	client, err := New(listener.Addr().String())
	if err != nil {
		t.Fatalf("New: %v", err)
	}
	defer client.Close()

	email, err := client.Email(context.Background(), "known")
	if err != nil || email != "viewer@example.com" {
		t.Fatalf("Email = %q, %v", email, err)
	}

	_, err = client.Email(context.Background(), "unknown")
	if status.Code(err) != codes.NotFound {
		t.Fatalf("code = %v, want NotFound", status.Code(err))
	}
}
