using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UserService.Infrastructure.Options;
using Xunit;

namespace UserService.UnitTests.Configuration;

public class SeedOptionsTests
{
    private static SeedOptions Bind(bool demoUsers, string demoPassword)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Seed:DemoUsers"] = demoUsers.ToString(),
                ["Seed:DemoPassword"] = demoPassword
            }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOptions<SeedOptions>()
            .BindConfiguration(SeedOptions.SectionName)
            .ValidateDataAnnotations();
        using var provider = services.BuildServiceProvider();

        return provider.GetRequiredService<IOptions<SeedOptions>>().Value;
    }

    [Theory]
    [InlineData("")]
    [InlineData("Short1a")]
    [InlineData("lowercase123")]
    [InlineData("UPPERCASE123")]
    [InlineData("NoDigitsHere")]
    public void SeedOptions_WithDemoUsersAndWeakPassword_FailsValidation(string password)
    {
        var exception = Assert.Throws<OptionsValidationException>(() => Bind(true, password));
        Assert.Contains("Seed:DemoPassword", exception.Message);
    }

    [Fact]
    public void SeedOptions_WhenDisabledWithoutPassword_PassesValidation()
    {
        Assert.False(Bind(false, "").DemoUsers);
    }
}
