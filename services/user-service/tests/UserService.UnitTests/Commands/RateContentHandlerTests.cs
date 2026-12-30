using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using UserService.Application.Commands.RateContent;
using UserService.Application.Interfaces;
using Xunit;

namespace UserService.UnitTests.Commands;

public class RateContentHandlerTests
{
    [Fact]
    public async Task RateContent_ValidRating_PayloadMatchesSample()
    {
        var publisher = new Mock<IRabbitMqPublisher>();
        string? payload = null;
        publisher
            .Setup(p => p.PublishAsync("user.events", "content.rated", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, string, CancellationToken>((_, _, body, _) => payload = body)
            .Returns(Task.CompletedTask);
        var handler = new RateContentHandler(
            Mock.Of<IContentRatingRepository>(), publisher.Object, NullLogger<RateContentHandler>.Instance);

        await handler.Handle(
            new RateContentCommand(Guid.NewGuid(), "65f1c0a2b3d4e5f601234567", 4), CancellationToken.None);

        Assert.NotNull(payload);
        using var expected = JsonDocument.Parse(EventSamples.Read("user.content.rated.json"));
        using var actual = JsonDocument.Parse(payload);
        AssertSameShape(expected.RootElement, actual.RootElement);
        Assert.Equal(
            expected.RootElement.GetProperty("eventType").GetString(),
            actual.RootElement.GetProperty("eventType").GetString());
        Assert.Equal(
            expected.RootElement.GetProperty("source").GetString(),
            actual.RootElement.GetProperty("source").GetString());
    }

    private static void AssertSameShape(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.ValueKind, actual.ValueKind);
        if (expected.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        Assert.Equal(
            expected.EnumerateObject().Select(p => p.Name).Order(),
            actual.EnumerateObject().Select(p => p.Name).Order());
        foreach (var property in expected.EnumerateObject())
        {
            AssertSameShape(property.Value, actual.GetProperty(property.Name));
        }
    }
}
