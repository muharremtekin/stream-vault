using System.Text;
using System.Text.Json;
using CatalogService.Application.Commands.UpdateVideoStatus;
using CatalogService.Domain.Enums;
using CatalogService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Microsoft.Extensions.Options;
using CatalogService.Infrastructure.Options;

namespace CatalogService.Infrastructure.Messaging;

public class EncodingResultConsumer : BackgroundService
{
    // Waits between the tries of one message; after the last try it goes to the dead-letter queue.
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60)
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EncodingResultConsumer> _logger;
    private readonly string _connectionString;
    private readonly string _queueName;

    public EncodingResultConsumer(
        IServiceScopeFactory scopeFactory,
        ILogger<EncodingResultConsumer> logger,
        IOptions<RabbitMqOptions> rabbitMqOptions)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _connectionString = rabbitMqOptions.Value.ConnectionString;
        _queueName = rabbitMqOptions.Value.QueueName;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Encoding result consumer started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConnectAndConsumeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RabbitMQ consumer error, reconnecting in 5 seconds...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        _logger.LogInformation("Encoding result consumer shut down gracefully.");
    }

    private async Task ConnectAndConsumeAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(_connectionString)
        };

        await using var connection = await factory.CreateConnectionAsync(stoppingToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

        _logger.LogInformation("Connected to RabbitMQ, consuming from queue {QueueName}", _queueName);

        var consumer = new AsyncEventingBasicConsumer(channel);

        consumer.ReceivedAsync += (_, ea) => ProcessDeliveryAsync(channel, ea, RetryDelays, stoppingToken);

        await channel.BasicConsumeAsync(
            queue: _queueName,
            autoAck: false,
            consumer: consumer,
            cancellationToken: stoppingToken);

        // Keep alive until cancelled
        var tcs = new TaskCompletionSource();
        stoppingToken.Register(() => tcs.TrySetResult());
        await tcs.Task;
    }

    internal async Task ProcessDeliveryAsync(
        IChannel channel, BasicDeliverEventArgs ea, TimeSpan[] retryDelays, CancellationToken stoppingToken)
    {
        try
        {
            var body = ea.Body.ToArray();
            var json = Encoding.UTF8.GetString(body);

            _logger.LogDebug("Received encoding result: {Json}", json);

            var message = Parse(json);
            if (message is null)
            {
                _logger.LogWarning("Failed to deserialize encoding result message");
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                return;
            }

            if (await HandleWithRetryAsync(message, retryDelays, stoppingToken))
            {
                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            else
            {
                // Retrying cannot help, so keep the message in the dead-letter queue.
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            }
        }
        catch (Exception ex) when (stoppingToken.IsCancellationRequested)
        {
            // Without ack or nack the broker delivers the message again.
            _logger.LogInformation(ex, "Shutdown interrupted an encoding result message, it stays in the queue");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing encoding result message");
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
    }

    private async Task<bool> HandleWithRetryAsync(
        EncodingResultMessage message, TimeSpan[] retryDelays, CancellationToken cancellationToken)
    {
        foreach (var delay in retryDelays)
        {
            try
            {
                return await HandleMessageAsync(message, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Error processing encoding result for JobId={JobId}, next try in {Delay}",
                    message.JobId, delay);
                await Task.Delay(delay, cancellationToken);
            }
        }

        return await HandleMessageAsync(message, cancellationToken);
    }

    // Results arrive in the event envelope (rule 3.4). Messages queued before that are flat.
    internal static EncodingResultMessage? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return root.Deserialize<EncodingResultMessage>();
        }

        var message = data.Deserialize<EncodingResultMessage>()!;
        message.EventId = Text("eventId");
        message.EventType = Text("eventType");
        message.Timestamp = Text("timestamp");
        message.Source = Text("source");
        message.CorrelationId = Text("correlationId");
        return message;

        string? Text(string name) =>
            root.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    /// <returns>False when the result can never be applied: unknown status, invalid data or missing content.</returns>
    internal async Task<bool> HandleMessageAsync(EncodingResultMessage message, CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Processing encoding result: EventId={EventId}, EventType={EventType}, Source={Source}, " +
            "CorrelationId={CorrelationId}, JobId={JobId}, ContentId={ContentId}, Status={Status}",
            message.EventId, message.EventType, message.Source,
            message.CorrelationId, message.JobId, message.ContentId, message.Status);

        using var scope = _scopeFactory.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        VideoStatus videoStatus;
        StreamingInfo? streamingInfo = null;

        if (message.Status == "completed")
        {
            videoStatus = VideoStatus.Ready;

            var manifestPath = $"{message.ContentId}/manifest.m3u8";

            var qualities = message.Outputs.Select(o => new QualityInfo(
                label: o.Quality,
                width: o.Width,
                height: o.Height,
                bitrateKbps: o.BitrateKbps,
                segmentCount: o.SegmentCount
            )).ToList();

            var encodedAt = DateTime.TryParse(message.CompletedAt, out var parsed)
                ? parsed.ToUniversalTime()
                : DateTime.UtcNow;

            streamingInfo = new StreamingInfo(
                durationSeconds: (int)message.DurationSeconds,
                availableQualities: qualities,
                manifestPath: manifestPath,
                thumbnailPath: $"{message.ContentId}/thumb_300x170.jpg",
                posterPath: $"{message.ContentId}/poster.jpg",
                encodedAt: encodedAt
            );
        }
        else if (message.Status == "failed")
        {
            videoStatus = VideoStatus.Error;
            _logger.LogWarning(
                "Encoding failed for ContentId={ContentId}, CorrelationId={CorrelationId}: {Error}",
                message.ContentId, message.CorrelationId, message.ErrorMessage);
        }
        else
        {
            _logger.LogWarning("Unknown encoding result status: {Status}", message.Status);
            return false;
        }

        var command = new UpdateVideoStatusCommand
        {
            ContentId = message.ContentId,
            VideoStatus = videoStatus,
            StreamingInfo = streamingInfo
        };

        bool result;
        try
        {
            result = await mediator.Send(command, cancellationToken);
        }
        catch (ValidationException ex)
        {
            _logger.LogWarning(ex, "Invalid encoding result for JobId={JobId}", message.JobId);
            return false;
        }

        if (!result)
        {
            _logger.LogWarning(
                "Failed to update video status for ContentId={ContentId}, content not found",
                message.ContentId);
        }

        return result;
    }
}
