using FluentValidation;

namespace UserService.Application.Commands.UpdateProfile;

public class UpdateProfileValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required.")
            .MaximumLength(20).WithMessage("Name must not exceed 20 characters.");

        RuleFor(x => x.Icon)
            .IsInEnum().WithMessage("Icon is not a valid profile icon.");
    }
}
