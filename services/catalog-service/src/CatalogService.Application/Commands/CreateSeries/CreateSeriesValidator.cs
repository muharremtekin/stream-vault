using CatalogService.Application.Commands.CreateMovie;
using FluentValidation;

namespace CatalogService.Application.Commands.CreateSeries;

public class CreateSeriesValidator : AbstractValidator<CreateSeriesCommand>
{
    public CreateSeriesValidator()
    {
        RuleFor(x => x.Title)
            .NotEmpty().WithMessage("Title is required.")
            .MaximumLength(200).WithMessage("Title must not exceed 200 characters.");

        RuleFor(x => x.Description)
            .NotEmpty().WithMessage("Description is required.")
            .MaximumLength(2000).WithMessage("Description must not exceed 2000 characters.");

        RuleFor(x => x.ReleaseYear)
            .InclusiveBetween(1888, DateTime.UtcNow.Year + 5)
            .WithMessage("Release year must be between 1888 and 5 years from now.");

        RuleFor(x => x.MaturityRating)
            .IsInEnum().WithMessage("Invalid maturity rating.");

        RuleFor(x => x.Genres)
            .NotEmpty().WithMessage("At least one genre is required.");

        RuleFor(x => x.Creator)
            .NotEmpty().WithMessage("Creator is required.")
            .MaximumLength(100).WithMessage("Creator name must not exceed 100 characters.");

        RuleFor(x => x.ThumbnailUrl)
            .NotEmpty().WithMessage("Thumbnail URL is required.")
            .Must(CreateMovieValidator.BeAValidUrl).WithMessage("Thumbnail URL must be a valid URL.");

        RuleFor(x => x.BannerUrl)
            .NotEmpty().WithMessage("Banner URL is required.")
            .Must(CreateMovieValidator.BeAValidUrl).WithMessage("Banner URL must be a valid URL.");

        RuleForEach(x => x.Cast).ChildRules(cast =>
        {
            cast.RuleFor(c => c.Name).NotEmpty().WithMessage("Cast member name is required.");
            cast.RuleFor(c => c.Role).NotEmpty().WithMessage("Cast member role is required.");
        });
    }
}
