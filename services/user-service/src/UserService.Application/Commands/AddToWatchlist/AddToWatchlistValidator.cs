using FluentValidation;

namespace UserService.Application.Commands.AddToWatchlist;

public class AddToWatchlistValidator : AbstractValidator<AddToWatchlistCommand>
{
    public AddToWatchlistValidator()
    {
        RuleFor(x => x.ContentId)
            .NotEmpty().WithMessage("ContentId is required.")
            .MaximumLength(256).WithMessage("ContentId must not exceed 256 characters.");

        RuleFor(x => x.ContentType)
            .IsInEnum().WithMessage("ContentType is not a valid content type.");
    }
}
