using CatalogService.Infrastructure.Discovery;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace CatalogService.UnitTests.Configuration;

public class ConsulRegistrationSettingsTests
{
    [Fact]
    public void CustomNameHostAndPortAreUsedByRegistrationAndHealthCheck()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ServiceRegistration:Name"] = "custom-catalog",
                ["ServiceRegistration:Port"] = "15100",
                ["Service:Host"] = "catalog.internal"
            }).Build();

        var settings = ConsulRegistrationSettings.FromConfiguration(configuration);
        Assert.Equal("custom-catalog", settings.Name);
        Assert.Equal("catalog.internal", settings.Host);
        Assert.Equal(15100, settings.Port);
        Assert.Equal("http://catalog.internal:15100/health/ready", settings.HealthCheckAddress);
    }

    [Fact]
    public void FromConfiguration_WithMissingHost_Throws()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ServiceRegistration:Name"] = "catalog-service",
                ["ServiceRegistration:Port"] = "5100"
            }).Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => ConsulRegistrationSettings.FromConfiguration(configuration));
        Assert.Contains("Service:Host", exception.Message);
    }
}
