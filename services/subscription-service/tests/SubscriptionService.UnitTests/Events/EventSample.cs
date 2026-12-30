using System.Text.Json;
using FluentAssertions;

namespace SubscriptionService.UnitTests.Events;

public static class EventSample
{
    public static void ShouldMatch(string payload, string eventType)
    {
        using var actual = JsonDocument.Parse(payload);
        using var sample = JsonDocument.Parse(Read(eventType));

        ShouldHaveSameShape(actual.RootElement, sample.RootElement, "$");
        actual.RootElement.GetProperty("eventType").GetString().Should().Be(eventType);
        actual.RootElement.GetProperty("source").GetString().Should().Be("subscription-service");
        actual.RootElement.GetProperty("timestamp").GetString().Should().EndWith("Z");
        actual.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    private static void ShouldHaveSameShape(JsonElement actual, JsonElement sample, string path)
    {
        actual.ValueKind.Should().Be(sample.ValueKind, path);

        if (sample.ValueKind != JsonValueKind.Object)
            return;

        actual.EnumerateObject().Select(p => p.Name).Should()
            .BeEquivalentTo(sample.EnumerateObject().Select(p => p.Name), path);

        foreach (var property in sample.EnumerateObject())
            ShouldHaveSameShape(actual.GetProperty(property.Name), property.Value, $"{path}.{property.Name}");
    }

    private static string Read(string eventType)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "proto", "events", $"{eventType}.json");
            if (File.Exists(file))
                return File.ReadAllText(file);
        }

        throw new FileNotFoundException($"Sample {eventType} not found.");
    }
}
