using System.Diagnostics;
using System.Text.Json;

namespace SubscriptionService.Application.Events;

public static class EventEnvelope
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<TData>(string eventType, TData data) =>
        JsonSerializer.Serialize(new
        {
            eventId = Guid.NewGuid(),
            eventType,
            timestamp = DateTime.UtcNow,
            source = "subscription-service",
            correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString(),
            data
        }, Options);
}
