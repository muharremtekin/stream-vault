package discovery

import (
	"fmt"
	"net/http"
	"sync"
	"time"

	consul "github.com/hashicorp/consul/api"
	"github.com/rs/zerolog/log"
)

const (
	// cacheTTL is how long a list of instances is used before Consul is asked again.
	cacheTTL = 5 * time.Second
	// requestTimeout is short because client requests wait for the answer.
	requestTimeout = time.Second
)

// ConsulClient wraps the HashiCorp Consul API client and provides methods
// for discovering healthy service instances.
type ConsulClient struct {
	client *consul.Client

	mu    sync.Mutex
	cache map[string]*serviceCache
}

// serviceCache stores the last known healthy instances and the time they
// were fetched, allowing short-lived caching to reduce Consul load.
type serviceCache struct {
	addresses []string
	fetchedAt time.Time
}

// NewConsulClient creates a new Consul client connected to the given address.
func NewConsulClient(address string) (*ConsulClient, error) {
	cfg := consul.DefaultConfig()
	cfg.Address = address
	cfg.HttpClient = &http.Client{Transport: cfg.Transport, Timeout: requestTimeout}

	client, err := consul.NewClient(cfg)
	if err != nil {
		return nil, fmt.Errorf("creating consul client: %w", err)
	}

	// Verify connectivity.
	_, err = client.Agent().Self()
	if err != nil {
		log.Warn().Err(err).Str("address", address).Msg("consul agent not reachable, continuing without discovery")
	}

	return &ConsulClient{
		client: client,
		cache:  make(map[string]*serviceCache),
	}, nil
}

// GetHealthyInstances returns the addresses (host:port) of all healthy
// instances of the named service. Results are cached for a short duration. When
// Consul does not answer, the last known addresses are used.
func (cc *ConsulClient) GetHealthyInstances(serviceName string) ([]string, error) {
	cc.mu.Lock()
	cached, known := cc.cache[serviceName]
	if known {
		if time.Since(cached.fetchedAt) < cacheTTL {
			cc.mu.Unlock()
			return cached.addresses, nil
		}
		// Only this call asks Consul. The others keep the old addresses, for
		// another cacheTTL if Consul does not answer.
		cached.fetchedAt = time.Now()
	}
	cc.mu.Unlock()

	entries, _, err := cc.client.Health().Service(serviceName, "", true, nil)
	if err != nil {
		if known {
			log.Warn().Err(err).Str("service", serviceName).Msg("consul query failed, using last known addresses")
			return cached.addresses, nil
		}
		return nil, fmt.Errorf("querying consul for service %q: %w", serviceName, err)
	}

	addresses := make([]string, 0, len(entries))
	for _, entry := range entries {
		addr := entry.Service.Address
		if addr == "" {
			addr = entry.Node.Address
		}
		port := entry.Service.Port
		addresses = append(addresses, fmt.Sprintf("%s:%d", addr, port))
	}

	if len(addresses) == 0 {
		cc.mu.Lock()
		delete(cc.cache, serviceName)
		cc.mu.Unlock()
		return nil, fmt.Errorf("no healthy instances found for service %q", serviceName)
	}

	cc.mu.Lock()
	cc.cache[serviceName] = &serviceCache{
		addresses: addresses,
		fetchedAt: time.Now(),
	}
	cc.mu.Unlock()

	log.Debug().Str("service", serviceName).Int("instances", len(addresses)).Msg("refreshed service instances from consul")

	return addresses, nil
}

// RegisterService registers the gateway itself with Consul so other services
// can discover it. The health check uses the gateway's /health endpoint.
func (cc *ConsulClient) RegisterService(id, name, address string, port int, healthURL string, interval time.Duration) error {
	reg := &consul.AgentServiceRegistration{
		ID:      id,
		Name:    name,
		Address: address,
		Port:    port,
		Check: &consul.AgentServiceCheck{
			HTTP:                           healthURL,
			Interval:                       interval.String(),
			Timeout:                        "5s",
			DeregisterCriticalServiceAfter: "30s",
		},
	}

	if err := cc.client.Agent().ServiceRegister(reg); err != nil {
		return fmt.Errorf("registering service %q with consul: %w", name, err)
	}

	log.Info().Str("id", id).Str("name", name).Msg("registered with consul")
	return nil
}

// DeregisterService removes the gateway from Consul's service registry.
func (cc *ConsulClient) DeregisterService(id string) error {
	if err := cc.client.Agent().ServiceDeregister(id); err != nil {
		return fmt.Errorf("deregistering service %q from consul: %w", id, err)
	}
	return nil
}
