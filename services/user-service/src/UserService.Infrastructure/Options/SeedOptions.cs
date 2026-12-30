using System.ComponentModel.DataAnnotations;

namespace UserService.Infrastructure.Options;

public class SeedOptions : IValidatableObject
{
    public const string SectionName = "Seed";

    public bool DemoUsers { get; set; }

    public string DemoPassword { get; set; } = string.Empty;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!DemoUsers)
            yield break;

        // Rule 8.3. The message must not include the value.
        if (DemoPassword.Length < 8
            || !DemoPassword.Any(char.IsUpper)
            || !DemoPassword.Any(char.IsLower)
            || !DemoPassword.Any(char.IsDigit))
        {
            yield return new ValidationResult(
                "Seed:DemoPassword must be at least 8 characters with an uppercase letter, a lowercase letter and a digit when Seed:DemoUsers is true.",
                [nameof(DemoPassword)]);
        }
    }
}
