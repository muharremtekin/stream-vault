using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SubscriptionService.Api.BackgroundServices;
using SubscriptionService.Application.DTOs;
using SubscriptionService.Application.Interfaces;
using SubscriptionService.Application.Queries.GetInvoices;
using SubscriptionService.Domain.Entities;
using SubscriptionService.Domain.Enums;
using SubscriptionService.Domain.Exceptions;
using SubscriptionService.Infrastructure.Persistence;
using SubscriptionService.Infrastructure.Persistence.Repositories;
using SubscriptionService.UnitTests.Events;
using Xunit;

namespace SubscriptionService.UnitTests.Integration;

public class CancelAtPeriodEndTests
{
    private readonly DbContextOptions<SubscriptionDbContext> _options =
        new DbContextOptionsBuilder<SubscriptionDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"), new InMemoryDatabaseRoot())
            .Options;

    [Fact]
    public async Task ProcessExpired_CancelledAtPeriodEnd_PublishesExpired()
    {
        var subscription = await AddAsync(periodEnd: DateTime.UtcNow.AddMinutes(-1), cancelled: true);

        await RunRenewalCycleAsync();

        await using var context = new SubscriptionDbContext(_options);
        context.Subscriptions.Single().Status.Should().Be(SubscriptionStatus.Expired);
        var message = context.OutboxMessages.Single();
        message.EventType.Should().Be("subscription.expired");
        EventSample.ShouldMatch(message.Payload, "subscription.subscription.expired");
        message.Payload.Should().Contain(subscription.Id.ToString());
    }

    [Fact]
    public async Task ProcessExpired_CancelledBeforePeriodEnd_ChangesNothing()
    {
        await AddAsync(periodEnd: DateTime.UtcNow.AddDays(10), cancelled: true);

        await RunRenewalCycleAsync();

        await using var context = new SubscriptionDbContext(_options);
        context.Subscriptions.Single().Status.Should().Be(SubscriptionStatus.Active);
        context.OutboxMessages.Should().BeEmpty();
    }

    [Fact]
    public async Task RenewalBatch_SubscriptionCancelledAfterItWasRead_IsNotRenewed()
    {
        var periodEnd = DateTime.UtcNow.AddMinutes(-1);
        var subscription = await AddAsync(periodEnd, cancelled: true);

        await using var context = new SubscriptionDbContext(_options);
        var renewed = await new SubscriptionRepository(context).UpdateRenewalBatchAsync([Renewal(subscription)]);

        renewed.Should().BeEmpty();
        context.Subscriptions.Single().PeriodEnd.Should().Be(periodEnd);
    }

    [Fact]
    public async Task RenewalBatch_SubscriptionCancelledBeforeTheSave_IsNotRenewed()
    {
        var periodEnd = DateTime.UtcNow.AddMinutes(-1);
        var subscription = await AddAsync(periodEnd, cancelled: false);

        await using var context = new SubscriptionDbContext(_options);
        await new SubscriptionRepository(context).UpdateRenewalBatchAsync([Renewal(subscription)]);

        await using (var other = new SubscriptionDbContext(_options))
        {
            var row = other.Subscriptions.Single();
            row.CancelledAt = DateTime.UtcNow;
            row.AutoRenew = false;
            await other.SaveChangesAsync();
        }

        var save = () => new SubscriptionUnitOfWork(context).SaveChangesAsync();

        await save.Should().ThrowAsync<SubscriptionCancelledException>();
        await using var result = new SubscriptionDbContext(_options);
        result.Subscriptions.Single().PeriodEnd.Should().Be(periodEnd);
    }

    [Fact]
    public async Task GetInvoices_AfterExpiry_ReturnsInvoices()
    {
        var subscription = await AddAsync(periodEnd: DateTime.UtcNow.AddMinutes(-1), cancelled: true);
        await RunRenewalCycleAsync();

        await using var context = new SubscriptionDbContext(_options);
        var handler = new GetInvoicesHandler(new InvoiceRepository(context));

        var invoices = await handler.Handle(new GetInvoicesQuery(subscription.UserId), CancellationToken.None);
        var strangers = await handler.Handle(new GetInvoicesQuery(Guid.NewGuid()), CancellationToken.None);

        invoices.Should().ContainSingle().Which.SubscriptionId.Should().Be(subscription.Id);
        strangers.Should().BeEmpty();
    }

    private static SubscriptionRenewalUpdate Renewal(Subscription subscription) => new()
    {
        SubscriptionId = subscription.Id,
        NewPeriodStart = subscription.PeriodEnd,
        NewPeriodEnd = subscription.PeriodEnd.AddDays(30),
        UpdatedAtUtc = DateTime.UtcNow
    };

    private async Task<Subscription> AddAsync(DateTime periodEnd, bool cancelled)
    {
        var subscription = new Subscription
        {
            UserId = Guid.NewGuid(),
            Plan = new Plan { Name = "Basic", Tier = PlanTier.Basic },
            Status = SubscriptionStatus.Active,
            PeriodStart = periodEnd.AddDays(-30),
            PeriodEnd = periodEnd,
            AutoRenew = !cancelled,
            CancelledAt = cancelled ? DateTime.UtcNow.AddDays(-1) : null
        };
        subscription.Invoices.Add(new Invoice { InvoiceNumber = "INV-1", Amount = 49.99m });

        await using var context = new SubscriptionDbContext(_options);
        context.Subscriptions.Add(subscription);
        await context.SaveChangesAsync();
        return subscription;
    }

    private async Task RunRenewalCycleAsync()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new SubscriptionDbContext(_options));
        services.AddScoped<ISubscriptionRepository, SubscriptionRepository>();
        services.AddScoped<IOutboxRepository, OutboxRepository>();
        services.AddScoped<ISubscriptionUnitOfWork, SubscriptionUnitOfWork>();
        await using var provider = services.BuildServiceProvider();

        var service = new SubscriptionRenewalService(
            provider,
            NullLogger<SubscriptionRenewalService>.Instance,
            Options.Create(new SubscriptionRenewalOptions { IntervalSeconds = 60, BatchSize = 10 }));

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(500);
        await service.StopAsync(CancellationToken.None);
    }
}
