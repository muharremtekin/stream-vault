using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using UserService.Application.Interfaces;
using UserService.Domain.Enums;
using Microsoft.Extensions.Options;
using UserService.Infrastructure.Options;

namespace UserService.Infrastructure.Messaging;

public class SubscriptionSyncConsumer : BackgroundService
{
    private static readonly ActivitySource ActivitySource = new("UserService");

    // Waits between the tries of one message; after the last try it goes to the dead-letter queue.
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60)
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SubscriptionSyncConsumer> _logger;
    private readonly string _connectionString;
    private readonly string _queueName;

    public SubscriptionSyncConsumer(
        IServiceScopeFactory scopeFactory,
        ILogger<SubscriptionSyncConsumer> logger,
        IOptions<RabbitMqOptions> rabbitMqOptions)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _connectionString = rabbitMqOptions.Value.ConnectionString;
        _queueName = "user.subscription-sync";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Subscription sync consumer started.");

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
                _logger.LogError(ex, "Subscription sync consumer error, reconnecting in 5 seconds...");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        _logger.LogInformation("Subscription sync consumer shut down gracefully.");
    }

    private async Task ConnectAndConsumeAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_connectionString) };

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

        var tcs = new TaskCompletionSource();
        stoppingToken.Register(() => tcs.TrySetResult());
        await tcs.Task;
    }

    internal async Task ProcessDeliveryAsync(
        IChannel channel, BasicDeliverEventArgs ea, TimeSpan[] retryDelays, CancellationToken stoppingToken)
    {
        // Extract trace context from AMQP headers
        ActivityContext parentContext = default;
        if (ea.BasicProperties.Headers?.TryGetValue("traceparent", out var tp) == true)
        {
            var traceparent = tp is byte[] tpBytes
                ? Encoding.UTF8.GetString(tpBytes)
                : tp?.ToString();
            if (traceparent is not null)
                ActivityContext.TryParse(traceparent, null, out parentContext);
        }

        using var activity = ActivitySource.StartActivity(
            "subscription-sync.process",
            ActivityKind.Consumer,
            parentContext,
            tags: new[] { new KeyValuePair<string, object?>("messaging.routing_key", ea.RoutingKey) });

        try
        {
            var body = ea.Body.ToArray();
            var json = Encoding.UTF8.GetString(body);
            var routingKey = ea.RoutingKey;

            _logger.LogDebug("Received subscription event with routing key {RoutingKey}: {Json}", routingKey, json);

            await HandleWithRetryAsync(routingKey, json, retryDelays, stoppingToken);
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
        }
        catch (JsonException ex)
        {
            // A redelivery cannot fix the body, so it goes to the dead-letter queue.
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogError(ex, "Rejecting unreadable subscription sync message");
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
        catch (Exception ex) when (stoppingToken.IsCancellationRequested)
        {
            // Without ack or nack the broker delivers the message again.
            _logger.LogInformation(ex, "Shutdown interrupted a subscription sync message, it stays in the queue");
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogError(ex, "Error processing subscription sync message");
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
    }

    private async Task HandleWithRetryAsync(
        string routingKey, string json, TimeSpan[] retryDelays, CancellationToken cancellationToken)
    {
        foreach (var delay in retryDelays)
        {
            try
            {
                await HandleMessageAsync(routingKey, json, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not JsonException && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Error processing {RoutingKey} message, next try in {Delay}", routingKey, delay);
                await Task.Delay(delay, cancellationToken);
            }
        }

        await HandleMessageAsync(routingKey, json, cancellationToken);
    }

    internal async Task HandleMessageAsync(string routingKey, string json, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var userRepository = scope.ServiceProvider.GetRequiredService<IUserRepository>();

        switch (routingKey)
        {
            case "subscription.created":
                var created = ReadData<SubscriptionCreatedMessage>(json);
                await UpdateUserTierAsync(userRepository, created.UserId, created.Tier, cancellationToken);
                break;

            case "subscription.cancelled":
                // The plan stays usable until the period ends; subscription.expired removes it.
                var cancelled = ReadData<SubscriptionCancelledMessage>(json);
                _logger.LogInformation(
                    "Subscription of user {UserId} cancelled, tier kept until {PeriodEnd}",
                    cancelled.UserId, cancelled.PeriodEnd);
                break;

            case "subscription.expired":
                var expired = ReadData<SubscriptionExpiredMessage>(json);
                await UpdateUserTierAsync(userRepository, expired.UserId, "Free", cancellationToken);
                break;

            case "plan.changed":
                var changed = ReadData<PlanChangedMessage>(json);
                await UpdateUserTierAsync(userRepository, changed.UserId, changed.NewTier, cancellationToken);
                break;

            default:
                _logger.LogWarning("Unknown routing key: {RoutingKey}", routingKey);
                break;
        }
    }

    // Messages published before the event envelope carry the fields at the root.
    private static T ReadData<T>(string json) where T : class, ISubscriptionMessage
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var data = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var inner)
            ? inner
            : root;

        var message = data.Deserialize<T>(JsonOptions);
        if (message is null || message.UserId == Guid.Empty)
        {
            throw new JsonException("Subscription message has no userId.");
        }

        return message;
    }

    private async Task UpdateUserTierAsync(
        IUserRepository userRepository,
        Guid userId,
        string tierString,
        CancellationToken cancellationToken)
    {
        // Admin is a role, not a plan, so no event may grant it.
        if (!Enum.TryParse<SubscriptionTier>(tierString, ignoreCase: true, out var tier)
            || !Enum.IsDefined(tier)
            || tier == SubscriptionTier.Admin)
        {
            _logger.LogWarning("Unknown subscription tier {Tier} for user {UserId}", tierString, userId);
            return;
        }

        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return;
        }

        // Don't downgrade admin users
        if (user.Role == SubscriptionTier.Admin)
        {
            return;
        }

        user.Role = tier;
        user.UpdatedAt = DateTime.UtcNow;
        await userRepository.UpdateAsync(user, cancellationToken);
        _logger.LogInformation("Updated user {UserId} tier to {Tier}", userId, tier);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
}
