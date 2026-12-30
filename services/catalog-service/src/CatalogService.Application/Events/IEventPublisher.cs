namespace CatalogService.Application.Events;

public interface IEventPublisher
{
    /// <param name="payload">The message body as JSON, sent as it is.</param>
    Task PublishAsync(string routingKey, string payload, CancellationToken cancellationToken = default);
}
