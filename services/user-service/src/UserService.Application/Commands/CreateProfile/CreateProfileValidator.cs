using FluentValidation;

namespace UserService.Application.Commands.CreateProfile;

public class CreateProfileValidator : AbstractValidator<CreateProfileCommand>
{
    public CreateProfileValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required.")
            .MaximumLength(20).WithMessage("Name must not exceed 20 characters.");

        RuleFor(x => x.Icon)
            .IsInEnum().WithMessage("Icon is not a valid profile icon.");
    }
}
