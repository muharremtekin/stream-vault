using FluentValidation;

namespace SubscriptionService.Application.Queries.GetPaymentHistory;

public class GetPaymentHistoryValidator : AbstractValidator<GetPaymentHistoryQuery>
{
    public GetPaymentHistoryValidator()
    {
        RuleFor(x => x.Limit)
            .InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");

        RuleFor(x => x.Offset)
            .GreaterThanOrEqualTo(0).WithMessage("Offset must not be negative.");
    }
}
