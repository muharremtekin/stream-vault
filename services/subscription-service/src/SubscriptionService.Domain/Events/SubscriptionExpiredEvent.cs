namespace SubscriptionService.Domain.Events;

public record SubscriptionExpiredEvent(
    Guid SubscriptionId,
    Guid UserId,
    Guid PlanId,
    DateTime PeriodEnd,
    DateTime ExpiredAt
);
