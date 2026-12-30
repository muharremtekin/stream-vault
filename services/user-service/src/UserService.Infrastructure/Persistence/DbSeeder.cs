using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UserService.Application.Interfaces;
using UserService.Domain.Entities;
using UserService.Domain.Enums;
using UserService.Infrastructure.Options;

namespace UserService.Infrastructure.Persistence;

public class DbSeeder
{
    private readonly UserDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly SeedOptions _options;
    private readonly ILogger<DbSeeder> _logger;

    private static readonly (string Email, SubscriptionTier Role)[] SeedUsers =
    [
        ("admin@streamvault.com",    SubscriptionTier.Admin),
        ("premium@streamvault.com",  SubscriptionTier.Premium),
        ("standard@streamvault.com", SubscriptionTier.Standard),
        ("basic@streamvault.com",    SubscriptionTier.Basic),
        ("free@streamvault.com",     SubscriptionTier.Free),
    ];

    public DbSeeder(
        UserDbContext context,
        IPasswordHasher passwordHasher,
        IOptions<SeedOptions> options,
        ILogger<DbSeeder> logger)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _options = options.Value;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.DemoUsers)
            return;

        foreach (var (email, role) in SeedUsers)
        {
            var exists = await _context.Users.AnyAsync(u => u.Email == email, cancellationToken);
            if (exists)
            {
                _logger.LogDebug("Seed user {Email} already exists. Skipping.", email);
                continue;
            }

            var user = new User
            {
                Id = Guid.NewGuid(),
                Email = email,
                PasswordHash = _passwordHasher.Hash(_options.DemoPassword),
                Role = role,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };

            _context.Users.Add(user);
            _logger.LogInformation("Seeded user {Email} with role {Role}.", email, role);
        }

        await _context.SaveChangesAsync(cancellationToken);
    }
}
