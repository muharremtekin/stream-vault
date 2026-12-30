using Microsoft.Extensions.Configuration;
using SubscriptionService.Infrastructure.Discovery;
using Xunit;

namespace SubscriptionService.UnitTests.Configuration;

public class ConsulRegistrationSettingsTests
{
    [Fact]
    public void CustomNameHostAndPortAreUsedByRegistrationAndHealthCheck()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ServiceRegistration:Name"] = "custom-subscription",
                ["ServiceRegistration:Port"] = "15007",
                ["Service:Host"] = "subscription.internal"
            }).Build();

        var settings = ConsulRegistrationSettings.FromConfiguration(configuration);
        Assert.Equal("custom-subscription", settings.Name);
        Assert.Equal("subscription.internal", settings.Host);
        Assert.Equal(15007, settings.Port);
        Assert.Equal("http://subscription.internal:15007/health/ready", settings.HealthCheckAddress);
    }

    [Fact]
    public void FromConfiguration_WithMissingHost_Throws()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ServiceRegistration:Name"] = "subscription-service",
                ["ServiceRegistration:Port"] = "5007"
            }).Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => ConsulRegistrationSettings.FromConfiguration(configuration));
        Assert.Contains("Service:Host", exception.Message);
    }
}
