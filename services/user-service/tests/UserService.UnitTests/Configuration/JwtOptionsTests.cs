using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UserService.Infrastructure.Options;
using Xunit;

namespace UserService.UnitTests.Configuration;

public class JwtOptionsTests
{
    [Fact]
    public void JwtOptions_WithShortSecret_FailsValidation()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Jwt:Secret"] = "too-short",
                ["Jwt:Issuer"] = "streamvault",
                ["Jwt:Audience"] = "StreamVault.Client",
                ["Jwt:ExpiresInMinutes"] = "60",
                ["Jwt:RefreshTokenExpirationDays"] = "30"
            }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations();
        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<JwtOptions>>().Value);
        Assert.Contains("Jwt:Secret", exception.Message);
    }
}
