using System.ComponentModel.DataAnnotations;

namespace UserService.Infrastructure.Options;

public class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required(ErrorMessage = "Jwt:Secret is required.")]
    [MinLength(32, ErrorMessage = "Jwt:Secret must be at least 32 characters.")]
    public string Secret { get; set; } = string.Empty;

    [Required(ErrorMessage = "Jwt:Issuer is required.")]
    public string Issuer { get; set; } = string.Empty;

    [Required(ErrorMessage = "Jwt:Audience is required.")]
    public string Audience { get; set; } = string.Empty;

    [Range(1, 60, ErrorMessage = "Jwt:ExpiresInMinutes must be between 1 and 60.")]
    public int ExpiresInMinutes { get; set; }

    [Range(1, 365, ErrorMessage = "Jwt:RefreshTokenExpirationDays must be between 1 and 365.")]
    public int RefreshTokenExpirationDays { get; set; }
}
