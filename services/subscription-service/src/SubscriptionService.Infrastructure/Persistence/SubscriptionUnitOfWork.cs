using Microsoft.EntityFrameworkCore;
using Npgsql;
using SubscriptionService.Application.Interfaces;
using SubscriptionService.Domain.Entities;
using SubscriptionService.Domain.Exceptions;
using SubscriptionService.Infrastructure.Persistence.Configurations;

namespace SubscriptionService.Infrastructure.Persistence;

public class SubscriptionUnitOfWork : ISubscriptionUnitOfWork
{
    private readonly SubscriptionDbContext _context;

    public SubscriptionUnitOfWork(SubscriptionDbContext context)
    {
        _context = context;
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(e => e.Entity is Subscription))
        {
            _context.ChangeTracker.Clear();
            throw new SubscriptionCancelledException("The subscription was cancelled in the meantime.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: SubscriptionConfiguration.OpenSubscriptionIndex
                or SagaStateConfiguration.IdempotencyKeyIndex
        } violation)
        {
            var userId = ex.Entries.Select(e => e.Entity).OfType<Subscription>().FirstOrDefault()?.UserId;

            // The rejected rows stay tracked and would be sent again by a later save.
            _context.ChangeTracker.Clear();

            if (violation.ConstraintName == SagaStateConfiguration.IdempotencyKeyIndex)
                throw new IdempotencyConflictException("A request with this Idempotency-Key was already received.", ex);

            throw userId is null
                ? new ActiveSubscriptionExistsException()
                : new ActiveSubscriptionExistsException(userId.Value);
        }
    }

    public void DiscardPendingChanges()
    {
        _context.ChangeTracker.Clear();
    }
}
