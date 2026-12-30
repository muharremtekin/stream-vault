namespace SubscriptionService.Domain.Events;

public record SubscriptionRenewedEvent(
    Guid SubscriptionId,
    Guid UserId,
    Guid PlanId,
    DateTime PeriodStart,
    DateTime PeriodEnd
);
