using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;
using SubscriptionService.Application.DTOs;
using SubscriptionService.Application.Events;
using SubscriptionService.Application.Interfaces;
using SubscriptionService.Domain.Entities;
using SubscriptionService.Domain.Enums;
using SubscriptionService.Domain.Events;

namespace SubscriptionService.Api.BackgroundServices;

public class SubscriptionRenewalService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<SubscriptionRenewalService> _logger;
    private readonly SubscriptionRenewalOptions _options;

    private static readonly Meter Meter = new("SubscriptionService.Renewal");
    private static readonly Counter<long> BatchCounter = Meter.CreateCounter<long>("subscription.renewal.batches");
    private static readonly Counter<long> ProcessedCounter = Meter.CreateCounter<long>("subscription.renewal.processed");
    private static readonly Histogram<double> BatchDurationMs = Meter.CreateHistogram<double>("subscription.renewal.batch.duration.ms");

    public SubscriptionRenewalService(
        IServiceProvider serviceProvider,
        ILogger<SubscriptionRenewalService> logger,
        IOptions<SubscriptionRenewalOptions> options)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Subscription renewal service started. Interval={IntervalSeconds}s, BatchSize={BatchSize}",
            _options.IntervalSeconds,
            _options.BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessExpiredSubscriptionsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing expired subscriptions.");
            }

            await Task.Delay(TimeSpan.FromSeconds(_options.IntervalSeconds), stoppingToken);
        }

        _logger.LogInformation("Subscription renewal service stopped.");
    }

    private async Task ProcessExpiredSubscriptionsAsync(CancellationToken cancellationToken)
    {
        var totalProcessed = 0;
        var totalRenewed = 0;
        var totalExpired = 0;
        var batchNumber = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var stopwatch = Stopwatch.StartNew();
            using var scope = _serviceProvider.CreateScope();
            var subscriptionRepository = scope.ServiceProvider.GetRequiredService<ISubscriptionRepository>();
            var outboxRepository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<ISubscriptionUnitOfWork>();

            var expiredSubscriptions = await subscriptionRepository
                .GetExpiredSubscriptionsAsync(_options.BatchSize, cancellationToken);

            if (expiredSubscriptions.Count == 0)
            {
                break;
            }

            batchNumber++;
            totalProcessed += expiredSubscriptions.Count;

            var processedAtUtc = DateTime.UtcNow;
            var toExpire = expiredSubscriptions
                .Where(subscription => !subscription.AutoRenew)
                .Select(subscription => subscription.Id)
                .ToArray();
            var renewals = expiredSubscriptions
                .Where(subscription => subscription.AutoRenew)
                .Select(subscription => new SubscriptionRenewalUpdate
                {
                    SubscriptionId = subscription.Id,
                    NewPeriodStart = subscription.PeriodEnd,
                    NewPeriodEnd = subscription.PeriodEnd.AddDays(30),
                    UpdatedAtUtc = processedAtUtc
                })
                .ToArray();

            var expired = toExpire.Length > 0
                ? await subscriptionRepository.ExpireSubscriptionsAsync(toExpire, processedAtUtc, cancellationToken)
                : [];
            var renewed = renewals.Length > 0
                ? await subscriptionRepository.UpdateRenewalBatchAsync(renewals, cancellationToken)
                : [];

            foreach (var subscription in expired)
            {
                await outboxRepository.AddAsync(new OutboxMessage
                {
                    EventType = "subscription.expired",
                    Payload = EventEnvelope.Serialize("subscription.subscription.expired", new SubscriptionExpiredEvent(
                        subscription.Id,
                        subscription.UserId,
                        subscription.PlanId,
                        subscription.PeriodEnd,
                        processedAtUtc))
                }, cancellationToken);
            }

            foreach (var subscription in renewed)
            {
                await outboxRepository.AddAsync(new OutboxMessage
                {
                    EventType = "subscription.renewed",
                    Payload = EventEnvelope.Serialize("subscription.subscription.renewed", new SubscriptionRenewedEvent(
                        subscription.Id,
                        subscription.UserId,
                        subscription.PlanId,
                        subscription.PeriodStart,
                        subscription.PeriodEnd))
                }, cancellationToken);
            }

            var changed = expired.Count + renewed.Count;
            if (changed > 0)
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
                totalExpired += expired.Count;
                totalRenewed += renewed.Count;
            }

            stopwatch.Stop();
            BatchCounter.Add(1);
            ProcessedCounter.Add(expiredSubscriptions.Count);
            BatchDurationMs.Record(stopwatch.Elapsed.TotalMilliseconds);

            _logger.LogInformation(
                "Processed renewal batch {BatchNumber}. Retrieved={RetrievedCount}, Renewed={RenewedCount}, Expired={ExpiredCount}, DurationMs={DurationMs}.",
                batchNumber,
                expiredSubscriptions.Count,
                renewed.Count,
                expired.Count,
                stopwatch.Elapsed.TotalMilliseconds);

            // A full batch that changed nothing would be read again at once.
            if (changed == 0 || expiredSubscriptions.Count < _options.BatchSize)
            {
                break;
            }
        }

        if (totalProcessed > 0)
        {
            _logger.LogInformation(
                "Completed subscription renewal cycle. Processed={ProcessedCount}, Renewed={RenewedCount}, Expired={ExpiredCount}, Batches={BatchCount}.",
                totalProcessed,
                totalRenewed,
                totalExpired,
                batchNumber);
        }
    }

}
