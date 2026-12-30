using Consul;
using SubscriptionService.Infrastructure.Discovery;

namespace SubscriptionService.Api.Discovery;

public sealed class ConsulRegistrationService : BackgroundService
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly IConsulClient _consulClient;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<ConsulRegistrationService> _logger;
    private readonly AgentServiceRegistration _registration;

    public ConsulRegistrationService(
        IConsulClient consulClient,
        ConsulRegistrationSettings settings,
        IHostApplicationLifetime lifetime,
        ILogger<ConsulRegistrationService> logger)
    {
        _consulClient = consulClient;
        _lifetime = lifetime;
        _logger = logger;
        _registration = new AgentServiceRegistration
        {
            // A fixed id: a new container replaces the entry of one that was killed.
            ID = settings.Name,
            Name = settings.Name,
            Address = settings.Host,
            Port = settings.Port,
            Tags = new[] { "subscription", "billing", "api", "v1" },
            Check = new AgentServiceCheck
            {
                HTTP = settings.HealthCheckAddress,
                Interval = TimeSpan.FromSeconds(10),
                Timeout = TimeSpan.FromSeconds(5)
            }
        };
    }

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // stoppingToken comes only after Kestrel has finished its open requests.
        var stopping = _lifetime.ApplicationStopping;
        try
        {
            // Consul may start after this service.
            while (!await TryRegisterAsync(stopping))
                await Task.Delay(RetryDelay, stopping);

            await Task.Delay(Timeout.InfiniteTimeSpan, stopping);
        }
        catch (Exception) when (stopping.IsCancellationRequested)
        {
            // Normal shutdown.
        }

        await DeregisterAsync();
    }

    private async Task<bool> TryRegisterAsync(CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            await _consulClient.Agent.ServiceRegister(_registration, timeout.Token);
            _logger.LogInformation(
                "Registered service '{ServiceId}' with Consul at {Address}:{Port}.",
                _registration.ID, _registration.Address, _registration.Port);
            return true;
        }
        catch (Exception ex) when (!stopping.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Failed to register with Consul. Trying again in {RetryDelay}.", RetryDelay);
            return false;
        }
    }

    private async Task DeregisterAsync()
    {
        using var timeout = new CancellationTokenSource(RequestTimeout);
        try
        {
            await _consulClient.Agent.ServiceDeregister(_registration.ID, timeout.Token);
            _logger.LogInformation("Deregistered service '{ServiceId}' from Consul.", _registration.ID);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deregister from Consul.");
        }
    }
}
