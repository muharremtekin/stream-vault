using CatalogService.Application.Events;
using CatalogService.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client.Exceptions;

namespace CatalogService.Infrastructure.Messaging;

public class OutboxProcessor : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IEventPublisher _publisher;
    private readonly ILogger<OutboxProcessor> _logger;
    private readonly TimeSpan _interval = TimeSpan.FromSeconds(5);
    private const int MaxRetryCount = 10;
    private const int MaxRetryDelaySeconds = 300;

    public OutboxProcessor(
        IServiceProvider serviceProvider,
        IEventPublisher publisher,
        ILogger<OutboxProcessor> logger)
    {
        _serviceProvider = serviceProvider;
        _publisher = publisher;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Catalog outbox processor started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessOutboxMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing outbox messages.");
            }

            try
            {
                await Task.Delay(_interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        // Graceful shutdown: drain remaining outbox messages before exit
        _logger.LogInformation("Shutdown requested. Processing remaining outbox messages...");
        using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await ProcessOutboxMessagesAsync(shutdownCts.Token);
            _logger.LogInformation("Remaining outbox messages processed successfully.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process remaining outbox messages during shutdown.");
        }

        _logger.LogInformation("Catalog outbox processor stopped.");
    }

    internal async Task ProcessOutboxMessagesAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var outboxRepository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();

        var messages = await outboxRepository.GetUnprocessedAsync(50, cancellationToken);
        if (messages.Count == 0)
            return;

        _logger.LogDebug("Processing {Count} outbox messages.", messages.Count);

        foreach (var message in messages)
        {
            try
            {
                await _publisher.PublishAsync(
                    message.EventType,
                    message.Payload,
                    cancellationToken);

                await outboxRepository.MarkAsProcessedAsync(message.Id, cancellationToken);

                _logger.LogInformation(
                    "Published outbox message {MessageId} with routing key '{RoutingKey}'.",
                    message.Id, message.EventType);
            }
            catch (Exception ex) when (ex is BrokerUnreachableException or AlreadyClosedException or TimeoutException)
            {
                // The connection failed, not the message, so its retries stay for real failures.
                _logger.LogWarning(ex,
                    "Connection problem at outbox message {MessageId}. Trying again in the next cycle.",
                    message.Id);
                return;
            }
            catch (Exception ex)
            {
                var retry = message.RetryCount + 1;
                if (retry >= MaxRetryCount)
                {
                    _logger.LogError(ex,
                        "Outbox message {MessageId} failed {MaxRetry} times. EventType: {EventType}. Moving to dead-letter.",
                        message.Id, MaxRetryCount, message.EventType);

                    await outboxRepository.MarkAsDeadLetterAsync(message.Id, ex.Message, cancellationToken);
                    continue;
                }

                _logger.LogWarning(ex,
                    "Failed to publish outbox message {MessageId}. Retry {Retry}/{MaxRetry}.",
                    message.Id, retry, MaxRetryCount);

                var delay = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, retry), MaxRetryDelaySeconds));
                await outboxRepository.IncrementRetryAsync(
                    message.Id, ex.Message, DateTime.UtcNow.Add(delay), cancellationToken);
            }
        }
    }
}
