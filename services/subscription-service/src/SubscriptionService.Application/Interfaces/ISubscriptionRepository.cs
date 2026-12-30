using SubscriptionService.Application.DTOs;
using SubscriptionService.Domain.Entities;

namespace SubscriptionService.Application.Interfaces;

public interface ISubscriptionRepository
{
    Task<Subscription?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Subscription?> GetActiveByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<Subscription?> GetPendingByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<SubscriptionDto?> GetActiveDtoByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);
    Task AddAsync(Subscription subscription, CancellationToken cancellationToken = default);
    Task UpdateAsync(Subscription subscription, CancellationToken cancellationToken = default);
    Task<List<ExpiredSubscriptionBatchItem>> GetExpiredSubscriptionsAsync(
        int batchSize,
        CancellationToken cancellationToken = default);
    /// <summary>Stages the renewals that are still due and returns those rows. The caller saves.</summary>
    Task<List<Subscription>> UpdateRenewalBatchAsync(
        IReadOnlyCollection<SubscriptionRenewalUpdate> renewals,
        CancellationToken cancellationToken = default);
    /// <summary>Stages the expiry of the rows that are still due and returns them. The caller saves.</summary>
    Task<List<Subscription>> ExpireSubscriptionsAsync(
        IReadOnlyCollection<Guid> subscriptionIds,
        DateTime expiredAtUtc,
        CancellationToken cancellationToken = default);
}
