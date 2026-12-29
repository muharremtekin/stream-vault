using Microsoft.Extensions.Configuration;

namespace SubscriptionService.Infrastructure.Discovery;

public sealed record ConsulRegistrationSettings(string Name, string Host, int Port)
{
    public string HealthCheckAddress => $"http://{Host}:{Port}/health/ready";

    public static ConsulRegistrationSettings FromConfiguration(IConfiguration configuration)
    {
        var name = configuration["ServiceRegistration:Name"];
        var host = configuration["Service:Host"];
        var port = configuration.GetValue<int?>("ServiceRegistration:Port")
            ?? throw new InvalidOperationException("ServiceRegistration:Port is required.");

        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("ServiceRegistration:Name must not be empty.");
        if (string.IsNullOrWhiteSpace(host))
            throw new InvalidOperationException("Service:Host must not be empty.");
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("ServiceRegistration:Port must be between 1 and 65535.");

        return new ConsulRegistrationSettings(name, host, port);
    }
}
