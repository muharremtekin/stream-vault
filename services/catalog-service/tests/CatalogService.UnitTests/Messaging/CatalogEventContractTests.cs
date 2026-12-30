using System.Reflection;
using System.Text;
using System.Text.Json;
using CatalogService.Application.Commands.AddEpisode;
using CatalogService.Application.Commands.CreateMovie;
using CatalogService.Application.Commands.CreateSeries;
using CatalogService.Application.Commands.UpdateVideoStatus;
using CatalogService.Application.Events;
using CatalogService.Application.Interfaces;
using CatalogService.Domain.Entities;
using CatalogService.Domain.Enums;
using CatalogService.Domain.ValueObjects;
using CatalogService.Infrastructure.Messaging;
using CatalogService.Infrastructure.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RabbitMQ.Client;
using Xunit;

namespace CatalogService.UnitTests.Messaging;

public class CatalogEventContractTests
{
    private const string SeriesId = "65f1c0a2b3d4e5f601234567";

    private readonly Mock<IMovieRepository> _movies = new();
    private readonly Mock<ISeriesRepository> _series = new();
    private readonly Mock<IOutboxRepository> _outbox = new();
    private OutboxMessage? _message;

    public CatalogEventContractTests()
    {
        _outbox
            .Setup(r => r.AddAsync(It.IsAny<OutboxMessage>(), It.IsAny<CancellationToken>()))
            .Callback<OutboxMessage, CancellationToken>((message, _) => _message = message);
    }

    [Fact]
    public async Task CreateMovie_ValidCommand_PayloadMatchesSample()
    {
        var handler = new CreateMovieHandler(_movies.Object, _outbox.Object);

        await handler.Handle(new CreateMovieCommand
        {
            Title = "Interstellar",
            OriginalTitle = null,
            Description = "A journey.",
            ReleaseYear = 2014,
            DurationMinutes = 169,
            MaturityRating = MaturityRating.PG13,
            Genres = ["SciFi"],
            Cast = [new CastMemberInput("Anne Hathaway", "Brand")],
            Director = "Christopher Nolan",
            Tags = ["space"]
        }, CancellationToken.None);

        var data = AssertMatchesSample("content.created", "catalog.content.created.json");
        Assert.Equal(Keys(Sample("catalog.content.created.json")), Keys(data));
        Assert.Equal("PG13", data.GetProperty("maturityRating").GetString());
        Assert.Equal(10140, data.GetProperty("durationSeconds").GetInt32());
        Assert.Equal("Anne Hathaway", data.GetProperty("castNames")[0].GetString());
        Assert.Equal("", data.GetProperty("originalTitle").GetString());
        Assert.Equal("", data.GetProperty("creator").GetString());
    }

    [Fact]
    public async Task CreateSeries_ValidCommand_PayloadMatchesSample()
    {
        var handler = new CreateSeriesHandler(_series.Object, _outbox.Object);

        await handler.Handle(new CreateSeriesCommand
        {
            Title = "Dark",
            Description = "A small town.",
            ReleaseYear = 2017,
            MaturityRating = MaturityRating.R,
            Genres = ["Drama"],
            Cast = [new CastMemberInput("Louis Hofmann", "Jonas")],
            Creator = "Baran bo Odar"
        }, CancellationToken.None);

        var data = AssertMatchesSample("content.created", "catalog.content.created.json");
        Assert.Equal(Keys(Sample("catalog.content.created.json")), Keys(data));
        Assert.Equal("Baran bo Odar", data.GetProperty("creator").GetString());
        Assert.Equal("Baran bo Odar", data.GetProperty("director").GetString());
        Assert.Equal("R", data.GetProperty("maturityRating").GetString());
        Assert.Empty(data.GetProperty("tags").EnumerateArray());
        Assert.Equal(0, data.GetProperty("durationSeconds").GetInt32());
    }

    [Fact]
    public async Task AddEpisode_ValidCommand_PayloadMatchesSample()
    {
        SetupSeries();
        var handler = new AddEpisodeHandler(_series.Object, _outbox.Object);

        await handler.Handle(new AddEpisodeCommand
        {
            SeriesId = SeriesId,
            SeasonNumber = 2,
            EpisodeNumber = 1,
            Title = "Beginnings",
            Description = "First.",
            DurationMinutes = 50
        }, CancellationToken.None);

        var data = AssertMatchesSample("content.updated", "catalog.content.updated.json");
        Assert.Equal(
            ["contentId", "contentType", "episodeCount", "episodeNumber", "seasonCount", "seasonNumber", "updatedAt"],
            Keys(data));
        Assert.Equal(2, data.GetProperty("seasonCount").GetInt32());
        Assert.Equal(2, data.GetProperty("episodeCount").GetInt32());
    }

    [Fact]
    public async Task UpdateVideoStatus_Movie_PayloadMatchesSample()
    {
        _movies
            .Setup(r => r.GetByIdAsync(SeriesId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Movie { Id = SeriesId });

        await CreateVideoStatusHandler().Handle(
            new UpdateVideoStatusCommand { ContentId = SeriesId, VideoStatus = VideoStatus.Ready },
            CancellationToken.None);

        var data = AssertMatchesSample("content.updated", "catalog.content.updated.json");
        Assert.Equal(["contentId", "contentType", "updatedAt", "videoStatus"], Keys(data));
    }

    [Fact]
    public async Task UpdateVideoStatus_Episode_PayloadMatchesSample()
    {
        SetupSeries();

        await CreateVideoStatusHandler().Handle(
            new UpdateVideoStatusCommand { ContentId = $"{SeriesId}_s1_e1", VideoStatus = VideoStatus.Ready },
            CancellationToken.None);

        var data = AssertMatchesSample("content.updated", "catalog.content.updated.json");
        Assert.Equal(
            ["contentId", "contentType", "episodeNumber", "seasonNumber", "seriesId", "updatedAt", "videoStatus"],
            Keys(data));
        Assert.Equal("episode", data.GetProperty("contentType").GetString());
    }

    [Fact]
    public async Task OutboxProcessor_PendingMessage_PublishesPayloadUnchanged()
    {
        var pending = new OutboxMessage { EventType = "content.created", Payload = """{"eventId":"1","data":{}}""" };
        _outbox
            .Setup(r => r.GetUnprocessedAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pending]);
        var published = new TaskCompletionSource();
        var publisher = new Mock<IEventPublisher>();
        publisher
            .Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => published.TrySetResult())
            .Returns(Task.CompletedTask);
        using var provider = new ServiceCollection().AddSingleton(_outbox.Object).BuildServiceProvider();
        using var processor = new OutboxProcessor(provider, publisher.Object, NullLogger<OutboxProcessor>.Instance);

        await processor.StartAsync(CancellationToken.None);
        // StartAsync does not wait for the first cycle
        await published.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await processor.StopAsync(CancellationToken.None);

        publisher.Verify(
            p => p.PublishAsync("content.created", pending.Payload, It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task RabbitMqPublisher_JsonPayload_SendsItWithoutEncodingAgain()
    {
        const string payload = """{"eventId":"1","data":{}}""";
        var channel = new Mock<IChannel>();
        channel.Setup(c => c.IsOpen).Returns(true);
        var publisher = new RabbitMqPublisher(
            Options.Create(new RabbitMqOptions()), NullLogger<RabbitMqPublisher>.Instance);
        typeof(RabbitMqPublisher)
            .GetField("_channel", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(publisher, channel.Object);

        await publisher.PublishAsync("content.created", payload);

        var publish = Assert.Single(channel.Invocations, i => i.Method.Name == nameof(IChannel.BasicPublishAsync));
        var body = publish.Arguments.OfType<ReadOnlyMemory<byte>>().Single();
        Assert.Equal(payload, Encoding.UTF8.GetString(body.Span));
    }

    private UpdateVideoStatusHandler CreateVideoStatusHandler() => new(
        _movies.Object, _series.Object, _outbox.Object, NullLogger<UpdateVideoStatusHandler>.Instance);

    private void SetupSeries()
    {
        var season = new Season(1, 2017);
        season.AddEpisode(new Episode(1, "Secrets", "Pilot.", Duration.FromMinutes(50), ""));
        _series
            .Setup(r => r.GetByIdAsync(SeriesId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Series { Id = SeriesId, ReleaseYear = 2017, Seasons = [season] });
    }

    private static JsonElement Sample(string name) =>
        EventSamples.Parse(EventSamples.Read(name)).GetProperty("data");

    private static string[] Keys(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private JsonElement AssertMatchesSample(string routingKey, string sampleName)
    {
        Assert.NotNull(_message);
        Assert.Equal(routingKey, _message.EventType);

        var sample = EventSamples.Parse(EventSamples.Read(sampleName));
        var payload = EventSamples.Parse(_message.Payload);

        Assert.Equal(Keys(sample), Keys(payload));
        Assert.Equal(sample.GetProperty("eventType").GetString(), payload.GetProperty("eventType").GetString());
        Assert.Equal(sample.GetProperty("source").GetString(), payload.GetProperty("source").GetString());

        var sampleData = sample.GetProperty("data");
        var data = payload.GetProperty("data");
        foreach (var property in data.EnumerateObject())
        {
            Assert.True(sampleData.TryGetProperty(property.Name, out var expected), $"Unknown field {property.Name}");
            Assert.True(expected.ValueKind == property.Value.ValueKind, $"Wrong JSON type for {property.Name}");
            if (property.Value.ValueKind == JsonValueKind.Array)
                Assert.All(property.Value.EnumerateArray(), item => Assert.Equal(JsonValueKind.String, item.ValueKind));
        }

        return data;
    }
}
