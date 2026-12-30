package discovery

import (
	"context"
	"fmt"
	"net/http"
	"time"

	consul "github.com/hashicorp/consul/api"
	"github.com/rs/zerolog/log"
)

// ConsulClient manages Consul service registration.
type ConsulClient struct {
	client     *consul.Client
	serviceID  string
	retryDelay time.Duration

	// Set by Register: stop ends the attempts, done closes after the last one.
	stop context.CancelFunc
	done chan struct{}
}

// NewConsulClient creates a new Consul client.
func NewConsulClient(address string) (*ConsulClient, error) {
	cfg := consul.DefaultConfig()
	cfg.Address = address
	cfg.HttpClient = &http.Client{Transport: cfg.Transport, Timeout: 5 * time.Second}

	client, err := consul.NewClient(cfg)
	if err != nil {
		return nil, fmt.Errorf("creating consul client: %w", err)
	}

	return &ConsulClient{client: client, retryDelay: 5 * time.Second}, nil
}

// Register registers the recommendation service in the background. It tries again until
// Consul accepts, because Consul may start after this service.
func (c *ConsulClient) Register(serviceName string, port int, interval time.Duration) {
	ctx, stop := context.WithCancel(context.Background())
	c.serviceID, c.stop, c.done = serviceName, stop, make(chan struct{})

	reg := &consul.AgentServiceRegistration{
		ID:      serviceName,
		Name:    serviceName,
		Address: serviceName,
		Port:    port,
		Tags:    []string{"recommendation", "api", "v1"},
		Check: &consul.AgentServiceCheck{
			HTTP:     fmt.Sprintf("http://%s:%d/health/live", serviceName, port),
			Interval: interval.String(),
			Timeout:  "5s",
		},
	}

	go func() {
		defer close(c.done)
		for {
			err := c.client.Agent().ServiceRegisterOpts(reg, consul.ServiceRegisterOpts{}.WithContext(ctx))
			if err == nil {
				log.Info().Str("id", serviceName).Msg("registered with consul")
				return
			}
			if ctx.Err() == nil {
				log.Warn().Err(err).Msg("consul registration failed, trying again")
			}
			select {
			case <-ctx.Done():
				return
			case <-time.After(c.retryDelay):
			}
		}
	}()
}

// Deregister ends the registration attempts and removes the service from Consul.
func (c *ConsulClient) Deregister() error {
	if c.serviceID == "" {
		return nil
	}
	// A registration that is still running must not come after the removal.
	c.stop()
	<-c.done
	if err := c.client.Agent().ServiceDeregister(c.serviceID); err != nil {
		return fmt.Errorf("deregistering service %q from consul: %w", c.serviceID, err)
	}
	log.Info().Str("id", c.serviceID).Msg("deregistered from consul")
	return nil
}
