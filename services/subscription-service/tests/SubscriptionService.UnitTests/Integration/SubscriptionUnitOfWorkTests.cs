using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using SubscriptionService.Domain.Entities;
using SubscriptionService.Domain.Exceptions;
using SubscriptionService.Infrastructure.Persistence;
using Xunit;

namespace SubscriptionService.UnitTests.Integration;

public class SubscriptionUnitOfWorkTests
{
    [Fact]
    public async Task SaveChangesAsync_OpenSubscriptionIndexViolation_ThrowsActiveSubscriptionExists()
    {
        await using var context = CreateContext("idx_subscriptions_user_id_open");
        var subscription = new Subscription { UserId = Guid.NewGuid() };
        context.Subscriptions.Add(subscription);

        var act = () => new SubscriptionUnitOfWork(context).SaveChangesAsync();

        (await act.Should().ThrowAsync<ActiveSubscriptionExistsException>())
            .Which.UserId.Should().Be(subscription.UserId);
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task SaveChangesAsync_IdempotencyKeyIndexViolation_ThrowsIdempotencyConflict()
    {
        await using var context = CreateContext("idx_saga_states_idempotency_key");
        context.SagaStates.Add(new SagaState { IdempotencyKey = "user:key" });

        var act = () => new SubscriptionUnitOfWork(context).SaveChangesAsync();

        await act.Should().ThrowAsync<IdempotencyConflictException>();
        context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task SaveChangesAsync_OtherUniqueViolation_IsNotTranslated()
    {
        await using var context = CreateContext("idx_invoices_invoice_number");
        context.Invoices.Add(new Invoice());

        var act = () => new SubscriptionUnitOfWork(context).SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    private static SubscriptionDbContext CreateContext(string violatedConstraint)
    {
        var options = new DbContextOptionsBuilder<SubscriptionDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .AddInterceptors(new UniqueViolationInterceptor(violatedConstraint))
            .Options;

        return new SubscriptionDbContext(options);
    }

    // The in-memory provider does not enforce unique indexes, so raise what PostgreSQL would.
    private sealed class UniqueViolationInterceptor : SaveChangesInterceptor
    {
        private readonly string _constraint;

        public UniqueViolationInterceptor(string constraint)
        {
            _constraint = constraint;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var violation = new PostgresException(
                "duplicate key value violates unique constraint",
                "ERROR",
                "ERROR",
                PostgresErrorCodes.UniqueViolation,
                constraintName: _constraint);

            throw new DbUpdateException(
                "Save failed.",
                violation,
                eventData.Context!.ChangeTracker.Entries().ToList());
        }
    }
}
