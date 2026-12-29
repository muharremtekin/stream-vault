using CatalogService.Application.Commands.AddEpisode;
using FluentValidation.TestHelper;
using Xunit;

namespace CatalogService.UnitTests.Validators;

public class AddEpisodeValidatorTests
{
    private readonly AddEpisodeValidator _validator = new();

    private static AddEpisodeCommand CreateValidCommand() => new()
    {
        SeriesId = "507f1f77bcf86cd799439011",
        SeasonNumber = 1,
        EpisodeNumber = 1,
        Title = "Pilot",
        DurationMinutes = 45
    };

    // The web form allows an empty description and thumbnail URL.
    [Fact]
    public void Validate_WithoutDescriptionAndThumbnail_ShouldNotHaveErrors()
    {
        _validator.TestValidate(CreateValidCommand()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validate_EmptyCommand_ShouldHaveErrors()
    {
        var result = _validator.TestValidate(new AddEpisodeCommand
        {
            Description = new string('a', 2001),
            ThumbnailUrl = "not-a-url"
        });

        result.ShouldHaveValidationErrorFor(x => x.SeriesId);
        result.ShouldHaveValidationErrorFor(x => x.SeasonNumber);
        result.ShouldHaveValidationErrorFor(x => x.EpisodeNumber);
        result.ShouldHaveValidationErrorFor(x => x.Title);
        result.ShouldHaveValidationErrorFor(x => x.Description);
        result.ShouldHaveValidationErrorFor(x => x.DurationMinutes);
        result.ShouldHaveValidationErrorFor(x => x.ThumbnailUrl);
    }
}
