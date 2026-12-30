using CatalogService.Application.Commands.CreateMovie;
using FluentValidation;

namespace CatalogService.Application.Commands.AddEpisode;

public class AddEpisodeValidator : AbstractValidator<AddEpisodeCommand>
{
    public AddEpisodeValidator()
    {
        RuleFor(x => x.SeriesId)
            .NotEmpty().WithMessage("Series ID is required.");

        RuleFor(x => x.SeasonNumber)
            .GreaterThan(0).WithMessage("Season number must be greater than 0.");

        RuleFor(x => x.EpisodeNumber)
            .GreaterThan(0).WithMessage("Episode number must be greater than 0.");

        RuleFor(x => x.Title)
            .NotEmpty().WithMessage("Title is required.")
            .MaximumLength(200).WithMessage("Title must not exceed 200 characters.");

        RuleFor(x => x.Description)
            .MaximumLength(2000).WithMessage("Description must not exceed 2000 characters.");

        RuleFor(x => x.DurationMinutes)
            .GreaterThan(0).WithMessage("Duration must be greater than 0 minutes.")
            .LessThanOrEqualTo(600).WithMessage("Duration must not exceed 600 minutes.");

        RuleFor(x => x.ThumbnailUrl)
            .Must(CreateMovieValidator.BeAValidUrl).WithMessage("Thumbnail URL must be a valid URL.");
    }
}
