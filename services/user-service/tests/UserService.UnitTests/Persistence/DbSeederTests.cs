using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using UserService.Infrastructure.Options;
using UserService.Infrastructure.Persistence;
using UserService.Infrastructure.Services;
using Xunit;

namespace UserService.UnitTests.Persistence;

public class DbSeederTests
{
    private readonly UserDbContext _context = new(
        new DbContextOptionsBuilder<UserDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private readonly BCryptPasswordHasher _passwordHasher = new();

    private DbSeeder CreateSeeder(SeedOptions options) => new(
        _context,
        _passwordHasher,
        Microsoft.Extensions.Options.Options.Create(options),
        NullLogger<DbSeeder>.Instance);

    [Fact]
    public async Task SeedAsync_WithConfiguredPassword_HashesThatPassword()
    {
        const string password = "Configured1Value";
        var seeder = CreateSeeder(new SeedOptions { DemoUsers = true, DemoPassword = password });

        await seeder.SeedAsync();

        var users = await _context.Users.ToListAsync();
        Assert.Equal(5, users.Count);
        Assert.All(users, user => Assert.True(_passwordHasher.Verify(password, user.PasswordHash)));
    }

    [Fact]
    public async Task SeedAsync_WhenDisabled_CreatesNoUsers()
    {
        var seeder = CreateSeeder(new SeedOptions { DemoUsers = false });

        await seeder.SeedAsync();

        Assert.Empty(await _context.Users.ToListAsync());
    }
}
