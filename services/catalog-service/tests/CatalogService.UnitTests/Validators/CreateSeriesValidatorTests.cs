using CatalogService.Application.Commands.CreateSeries;
using CatalogService.Domain.Enums;
using FluentValidation.TestHelper;
using Xunit;

namespace CatalogService.UnitTests.Validators;

public class CreateSeriesValidatorTests
{
    private readonly CreateSeriesValidator _validator = new();

    private static CreateSeriesCommand CreateValidCommand() => new()
    {
        Title = "Test Series",
        Description = "A valid test series description.",
        ReleaseYear = 2024,
        MaturityRating = MaturityRating.PG13,
        Genres = new List<string> { "dram" },
        Creator = "Test Creator",
        ThumbnailUrl = "https://cdn.example.com/thumb.jpg",
        BannerUrl = "https://cdn.example.com/banner.jpg"
    };

    [Fact]
    public void Validate_ValidCommand_ShouldNotHaveErrors()
    {
        _validator.TestValidate(CreateValidCommand()).ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validate_EmptyCommand_ShouldHaveErrors()
    {
        var result = _validator.TestValidate(new CreateSeriesCommand
        {
            MaturityRating = (MaturityRating)99
        });

        result.ShouldHaveValidationErrorFor(x => x.Title);
        result.ShouldHaveValidationErrorFor(x => x.Description);
        result.ShouldHaveValidationErrorFor(x => x.ReleaseYear);
        result.ShouldHaveValidationErrorFor(x => x.MaturityRating);
        result.ShouldHaveValidationErrorFor(x => x.Genres);
        result.ShouldHaveValidationErrorFor(x => x.Creator);
        result.ShouldHaveValidationErrorFor(x => x.ThumbnailUrl);
        result.ShouldHaveValidationErrorFor(x => x.BannerUrl);
    }
}
