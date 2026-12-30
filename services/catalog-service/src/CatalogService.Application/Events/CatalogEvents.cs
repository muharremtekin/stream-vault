using System.Text.Json;
using CatalogService.Domain.Entities;

namespace CatalogService.Application.Events;

internal static class CatalogEvents
{
    public static OutboxMessage Created(object data) => Create("content.created", data);

    public static OutboxMessage Updated(object data) => Create("content.updated", data);

    // The outbox event type is the routing key; the envelope carries the full event name (rule 3.3).
    private static OutboxMessage Create(string routingKey, object data) => new()
    {
        EventType = routingKey,
        Payload = JsonSerializer.Serialize(new
        {
            eventId = Guid.NewGuid().ToString(),
            eventType = $"catalog.{routingKey}",
            timestamp = DateTime.UtcNow.ToString("O"),
            source = "catalog-service",
            correlationId = Guid.NewGuid().ToString(),
            data
        }),
        CreatedAt = DateTime.UtcNow
    };
}
