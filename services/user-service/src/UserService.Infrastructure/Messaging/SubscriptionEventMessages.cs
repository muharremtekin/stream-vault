namespace UserService.Infrastructure.Messaging;

public interface ISubscriptionMessage
{
    Guid UserId { get; }
}

public record SubscriptionCreatedMessage(
    Guid SubscriptionId,
    Guid UserId,
    Guid PlanId,
    string PlanName,
    string Tier,
    DateTime PeriodStart,
    DateTime PeriodEnd
) : ISubscriptionMessage;

public record SubscriptionCancelledMessage(
    Guid SubscriptionId,
    Guid UserId,
    DateTime CancelledAt,
    DateTime PeriodEnd
) : ISubscriptionMessage;

public record SubscriptionExpiredMessage(
    Guid SubscriptionId,
    Guid UserId,
    Guid PlanId,
    DateTime PeriodEnd,
    DateTime ExpiredAt
) : ISubscriptionMessage;

public record PlanChangedMessage(
    Guid SubscriptionId,
    Guid UserId,
    Guid OldPlanId,
    string OldTier,
    Guid NewPlanId,
    string NewTier,
    DateTime ChangedAt
) : ISubscriptionMessage;
