using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using UserService.Application.Interfaces;
using UserService.Domain.Entities;
using UserService.Infrastructure.Options;
using UserService.Infrastructure.Persistence;

namespace UserService.Infrastructure.Services;

public class JwtTokenService : ITokenService
{
    private readonly UserDbContext _context;
    private readonly JwtSecurityTokenHandler _tokenHandler;
    private readonly SigningCredentials _signingCredentials;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _expiresInMinutes;
    private readonly int _refreshTokenExpirationDays;

    public int AccessTokenExpirationSeconds => checked(_expiresInMinutes * 60);

    public JwtTokenService(IOptions<JwtOptions> jwtOptions, UserDbContext context)
    {
        _context = context;
        _tokenHandler = new JwtSecurityTokenHandler();

        var jwt = jwtOptions.Value;

        _signingCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
            SecurityAlgorithms.HmacSha256);

        _issuer = jwt.Issuer;
        _audience = jwt.Audience;
        _expiresInMinutes = jwt.ExpiresInMinutes;
        _refreshTokenExpirationDays = jwt.RefreshTokenExpirationDays;
    }

    public string GenerateAccessToken(User user)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Iat,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                ClaimValueTypes.Integer64),
            new("role", user.Role.ToString())
        };

        var token = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_expiresInMinutes),
            signingCredentials: _signingCredentials);

        return _tokenHandler.WriteToken(token);
    }

    public async Task<string> GenerateRefreshTokenAsync(User user, CancellationToken cancellationToken = default)
    {
        var randomBytes = new byte[64];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomBytes);

        var refreshTokenString = Convert.ToBase64String(randomBytes);

        var refreshToken = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Token = HashToken(refreshTokenString),
            ExpiresAt = DateTime.UtcNow.AddDays(_refreshTokenExpirationDays),
            CreatedAt = DateTime.UtcNow,
            IsRevoked = false
        };

        await _context.RefreshTokens.AddAsync(refreshToken, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        return refreshTokenString;
    }

    public async Task<Guid?> ConsumeRefreshTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var tokenHash = HashToken(token);
        var refreshToken = await _context.RefreshTokens
            .AsNoTracking()
            .Select(rt => new
            {
                rt.Id,
                rt.UserId,
                rt.Token,
                rt.IsRevoked,
                rt.ExpiresAt
            })
            .FirstOrDefaultAsync(
                rt => rt.Token == tokenHash && !rt.IsRevoked && rt.ExpiresAt > now,
                cancellationToken);

        if (refreshToken is null)
        {
            return null;
        }

        if (_context.Database.IsRelational())
        {
            var updatedRows = await _context.RefreshTokens
                .Where(rt => rt.Id == refreshToken.Id && !rt.IsRevoked && rt.ExpiresAt > now)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(rt => rt.IsRevoked, true),
                    cancellationToken);

            return updatedRows == 1 ? refreshToken.UserId : null;
        }

        var trackedToken = await _context.RefreshTokens
            .FirstOrDefaultAsync(
                rt => rt.Id == refreshToken.Id && !rt.IsRevoked && rt.ExpiresAt > now,
                cancellationToken);

        if (trackedToken is null)
        {
            return null;
        }

        trackedToken.IsRevoked = true;
        await _context.SaveChangesAsync(cancellationToken);
        return trackedToken.UserId;
    }

    // Tokens are 64 random bytes, so an unsalted fast hash is enough and keeps lookup by index.
    private static string HashToken(string token) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
