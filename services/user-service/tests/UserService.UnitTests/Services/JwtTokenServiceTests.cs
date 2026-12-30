using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UserService.Domain.Entities;
using UserService.Domain.Enums;
using UserService.Infrastructure.Options;
using UserService.Infrastructure.Persistence;
using UserService.Infrastructure.Services;
using Xunit;

namespace UserService.UnitTests.Services;

public class JwtTokenServiceTests : IDisposable
{
    private readonly UserDbContext _context;
    private readonly JwtTokenService _tokenService;

    public JwtTokenServiceTests()
    {
        var options = new DbContextOptionsBuilder<UserDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new UserDbContext(options);

        _tokenService = new JwtTokenService(CreateOptions(expiresInMinutes: 60), _context);
    }

    private static IOptions<JwtOptions> CreateOptions(int expiresInMinutes) => Options.Create(new JwtOptions
    {
        Secret = "StreamVault-Test-Secret-Key-Must-Be-At-Least-32-Characters!",
        Issuer = "streamvault",
        Audience = "StreamVault.Client.Test",
        ExpiresInMinutes = expiresInMinutes,
        RefreshTokenExpirationDays = 3
    });

    [Fact]
    public void GenerateAccessToken_ShouldReturnValidJwtToken()
    {
        // Arrange
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "test@example.com",
            Role = SubscriptionTier.Premium
        };

        // Act
        var token = _tokenService.GenerateAccessToken(user);

        // Assert
        Assert.NotNull(token);
        Assert.NotEmpty(token);

        var handler = new JwtSecurityTokenHandler();
        var jwtToken = handler.ReadJwtToken(token);

        Assert.Equal("streamvault", jwtToken.Issuer);
        Assert.Contains(jwtToken.Claims, c => c.Type == JwtRegisteredClaimNames.Sub && c.Value == user.Id.ToString());
        Assert.DoesNotContain(jwtToken.Claims, c => c.Type == JwtRegisteredClaimNames.Email);
    }

    [Fact]
    public void GenerateAccessToken_Always_IncludesIssuedAt()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var token = _tokenService.GenerateAccessToken(new User
        {
            Id = Guid.NewGuid(),
            Email = "iat@example.com",
            Role = SubscriptionTier.Free
        });

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        var issuedAt = Assert.Single(jwt.Claims, c => c.Type == JwtRegisteredClaimNames.Iat);
        Assert.InRange(long.Parse(issuedAt.Value), before, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    [Fact]
    public void GenerateAccessToken_ShouldIncludeRoleClaim()
    {
        // Arrange
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "admin@example.com",
            Role = SubscriptionTier.Premium
        };

        // Act
        var token = _tokenService.GenerateAccessToken(user);

        // Assert
        var handler = new JwtSecurityTokenHandler();
        var jwtToken = handler.ReadJwtToken(token);

        // JwtTokenService uses new Claim("role", ...) directly, not ClaimTypes.Role
        Assert.Contains(jwtToken.Claims, c =>
            c.Type == "role" && c.Value == "Premium");
    }

    [Fact]
    public async Task GenerateRefreshToken_ShouldReturnNonEmptyToken()
    {
        // Arrange
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "test@example.com",
            Role = SubscriptionTier.Free
        };

        // Act
        var refreshToken = await _tokenService.GenerateRefreshTokenAsync(user);

        // Assert
        Assert.NotNull(refreshToken);
        Assert.NotEmpty(refreshToken);
    }

    [Fact]
    public async Task GenerateRefreshToken_ShouldPersistTokenInDatabase()
    {
        // Arrange
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "test@example.com",
            Role = SubscriptionTier.Free
        };

        _context.Users.Add(user);
        _context.SaveChanges();

        // Act
        var refreshToken = await _tokenService.GenerateRefreshTokenAsync(user);

        // Assert
        var storedToken = _context.RefreshTokens.FirstOrDefault(rt => rt.Token == Sha256(refreshToken));
        Assert.NotNull(storedToken);
        Assert.Equal(user.Id, storedToken.UserId);
        Assert.False(storedToken.IsRevoked);
        Assert.True(storedToken.ExpiresAt > DateTime.UtcNow.AddDays(2));
        Assert.True(storedToken.ExpiresAt <= DateTime.UtcNow.AddDays(3).AddMinutes(1));
    }

    [Fact]
    public async Task GenerateRefreshTokenAsync_StoresHashOnly()
    {
        var refreshToken = await _tokenService.GenerateRefreshTokenAsync(new User { Id = Guid.NewGuid() });

        var stored = Assert.Single(_context.RefreshTokens);
        Assert.NotEqual(refreshToken, stored.Token);
        Assert.Equal(Sha256(refreshToken), stored.Token);
    }

    [Fact]
    public async Task ConsumeRefreshTokenAsync_WithStoredHash_ReturnsNull()
    {
        await _tokenService.GenerateRefreshTokenAsync(new User { Id = Guid.NewGuid() });

        var consumed = await _tokenService.ConsumeRefreshTokenAsync(_context.RefreshTokens.Single().Token);

        Assert.Null(consumed);
    }

    private static string Sha256(string token) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [Fact]
    public void GenerateAccessToken_WithCustomExpiration_ShouldMatchReportedLifetime()
    {
        var service = new JwtTokenService(CreateOptions(expiresInMinutes: 17), _context);
        var beforeIssue = DateTime.UtcNow;

        var token = service.GenerateAccessToken(new User
        {
            Id = Guid.NewGuid(),
            Email = "expiration@example.com",
            Role = SubscriptionTier.Free
        });

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);
        Assert.Equal(17 * 60, service.AccessTokenExpirationSeconds);
        Assert.InRange(jwt.ValidTo, beforeIssue.AddMinutes(17).AddSeconds(-1), DateTime.UtcNow.AddMinutes(17).AddSeconds(1));
    }

    [Fact]
    public async Task ConsumeRefreshTokenAsync_ShouldRevokeTokenAndReturnUserId()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "consume@example.com",
            Role = SubscriptionTier.Free
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        var refreshToken = await _tokenService.GenerateRefreshTokenAsync(user);

        var consumedUserId = await _tokenService.ConsumeRefreshTokenAsync(refreshToken);

        Assert.Equal(user.Id, consumedUserId);
        Assert.True(_context.RefreshTokens.Single(rt => rt.Token == Sha256(refreshToken)).IsRevoked);
    }

    [Fact]
    public async Task ConsumeRefreshTokenAsync_WithRevokedToken_ShouldReturnNull()
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "revoked@example.com",
            Role = SubscriptionTier.Free
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        var refreshToken = await _tokenService.GenerateRefreshTokenAsync(user);
        await _tokenService.ConsumeRefreshTokenAsync(refreshToken);

        var consumedAgain = await _tokenService.ConsumeRefreshTokenAsync(refreshToken);

        Assert.Null(consumedAgain);
    }

    [Fact]
    public void GenerateAccessToken_ShouldBeValidatable_WithCorrectKey()
    {
        // Arrange
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "validate@example.com",
            Role = SubscriptionTier.Premium
        };

        // Act
        var token = _tokenService.GenerateAccessToken(user);

        // Assert — validate the token programmatically
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = System.Text.Encoding.UTF8.GetBytes("StreamVault-Test-Secret-Key-Must-Be-At-Least-32-Characters!");
        var validationParams = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "streamvault",
            ValidateAudience = true,
            ValidAudience = "StreamVault.Client.Test",
            ValidateLifetime = true,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(key),
            ClockSkew = TimeSpan.Zero
        };

        var principal = tokenHandler.ValidateToken(token, validationParams, out var validatedToken);
        Assert.NotNull(principal);
        Assert.NotNull(validatedToken);
        // .NET maps "sub" → ClaimTypes.NameIdentifier when validating
        Assert.Equal(user.Id.ToString(),
            principal.FindFirst(ClaimTypes.NameIdentifier)?.Value);
        Assert.Null(principal.FindFirst(ClaimTypes.Email));
    }

    [Fact]
    public void GenerateAccessToken_WithExpiredToken_ShouldFailValidation()
    {
        // Arrange — service with 0-minute expiry
        var expiredService = new JwtTokenService(CreateOptions(expiresInMinutes: 0), _context);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "expired@example.com",
            Role = SubscriptionTier.Free
        };

        // Act
        var token = expiredService.GenerateAccessToken(user);

        // Assert — validation should fail due to expiry
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = System.Text.Encoding.UTF8.GetBytes("StreamVault-Test-Secret-Key-Must-Be-At-Least-32-Characters!");
        var validationParams = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = "streamvault",
            ValidateAudience = true,
            ValidAudience = "StreamVault.Client.Test",
            ValidateLifetime = true,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(key),
            ClockSkew = TimeSpan.Zero
        };

        Assert.Throws<Microsoft.IdentityModel.Tokens.SecurityTokenExpiredException>(() =>
            tokenHandler.ValidateToken(token, validationParams, out _));
    }

    public void Dispose()
    {
        _context.Dispose();
    }
}
