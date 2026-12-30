using System.Diagnostics;
using System.Text;
using CatalogService.Application.Events;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Microsoft.Extensions.Options;
using CatalogService.Infrastructure.Options;

namespace CatalogService.Infrastructure.Messaging;

public class RabbitMqPublisher : IEventPublisher, IAsyncDisposable
{
    private readonly ILogger<RabbitMqPublisher> _logger;
    private readonly string _connectionString;
    private readonly string _exchange;
    private readonly TimeSpan _publishTimeout = TimeSpan.FromSeconds(5);
    private IConnection? _connection;
    private IChannel? _channel;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _exchangeDeclared;

    public RabbitMqPublisher(IOptions<RabbitMqOptions> rabbitMqOptions, ILogger<RabbitMqPublisher> logger)
    {
        _logger = logger;
        _connectionString = rabbitMqOptions.Value.ConnectionString;
        _exchange = "catalog.events";
    }

    // For tests: an open connection and a short timeout.
    internal RabbitMqPublisher(
        IOptions<RabbitMqOptions> rabbitMqOptions,
        ILogger<RabbitMqPublisher> logger,
        IConnection connection,
        TimeSpan publishTimeout)
        : this(rabbitMqOptions, logger)
    {
        _connection = connection;
        _publishTimeout = publishTimeout;
    }

    public async Task PublishAsync(string routingKey, string payload, CancellationToken cancellationToken = default)
    {
        // The client waits for the confirm without a limit of its own.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_publishTimeout);

        try
        {
            await SendAsync(routingKey, payload, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Declaring first makes the next publish wait for an answer. Otherwise every
            // try would leave one more copy of the event with a blocked broker.
            _exchangeDeclared = false;
            throw new TimeoutException(
                $"RabbitMQ did not confirm '{routingKey}' within {_publishTimeout.TotalSeconds} seconds.");
        }
    }

    private async Task SendAsync(string routingKey, string payload, CancellationToken cancellationToken)
    {
        var channel = await GetChannelAsync(cancellationToken);

        if (!_exchangeDeclared)
        {
            await channel.ExchangeDeclareAsync(
                exchange: _exchange,
                type: ExchangeType.Topic,
                durable: true,
                autoDelete: false,
                cancellationToken: cancellationToken);
            _exchangeDeclared = true;
        }

        var body = Encoding.UTF8.GetBytes(payload);

        var properties = new BasicProperties
        {
            DeliveryMode = DeliveryModes.Persistent,
            ContentType = "application/json",
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = new Dictionary<string, object?>()
        };

        // Inject W3C trace context for distributed tracing
        if (Activity.Current is not null)
        {
            properties.Headers["traceparent"] = Activity.Current.Id;
            if (!string.IsNullOrEmpty(Activity.Current.TraceStateString))
                properties.Headers["tracestate"] = Activity.Current.TraceStateString;
        }

        await channel.BasicPublishAsync(
            exchange: _exchange,
            routingKey: routingKey,
            mandatory: true,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);

        _logger.LogDebug(
            "Published message to exchange '{Exchange}' with routing key '{RoutingKey}'",
            _exchange, routingKey);
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken = default)
    {
        if (_channel is { IsOpen: true })
            return _channel;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_channel is { IsOpen: true })
                return _channel;

            if (_connection is null || !_connection.IsOpen)
            {
                var factory = new ConnectionFactory { Uri = new Uri(_connectionString) };
                _connection = await factory.CreateConnectionAsync(cancellationToken);
                _logger.LogInformation("RabbitMQ connection established for catalog events.");
            }

            // With tracking, BasicPublishAsync returns after the confirm and throws on a nack or a returned message.
            _channel = await _connection.CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: true,
                    publisherConfirmationTrackingEnabled: true),
                cancellationToken);
            // A missing exchange closes the channel, so a new channel declares it again.
            _exchangeDeclared = false;
            _logger.LogInformation("RabbitMQ channel created for catalog events.");
            return _channel;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to establish RabbitMQ connection or channel.");
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
        {
            await _channel.CloseAsync();
            _channel.Dispose();
        }
        if (_connection is not null)
        {
            await _connection.CloseAsync();
            _connection.Dispose();
        }
        _lock.Dispose();
        GC.SuppressFinalize(this);
    }
}
