using FluentValidation;

namespace SubscriptionService.Application.Commands.ChangePlan;

public class ChangePlanValidator : AbstractValidator<ChangePlanCommand>
{
    public ChangePlanValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage("UserId is required.");

        RuleFor(x => x.NewPlanId)
            .NotEmpty().WithMessage("NewPlanId is required.");

        RuleFor(x => x.CardNumber)
            .NotEmpty().WithMessage("Card number is required.")
            .Length(13, 23).WithMessage("Card number must be between 13 and 23 characters.")
            .CreditCard().WithMessage("A valid card number is required.");

        // Stored as "userId:key" in a column of 200 characters.
        RuleFor(x => x.IdempotencyKey)
            .MaximumLength(128).WithMessage("Idempotency-Key must be at most 128 characters.");
    }
}
