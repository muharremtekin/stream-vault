using System.Text;
using CatalogService.Application.Commands.UpdateVideoStatus;
using CatalogService.Domain.Enums;
using CatalogService.Infrastructure.Messaging;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using CatalogService.Infrastructure.Options;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Xunit;

namespace CatalogService.UnitTests.Messaging;

public class EncodingResultConsumerTests
{
    private readonly Mock<IMediator> _mediatorMock;
    private readonly Mock<ILogger<EncodingResultConsumer>> _loggerMock;
    private readonly EncodingResultConsumer _consumer;

    public EncodingResultConsumerTests()
    {
        _mediatorMock = new Mock<IMediator>();
        _loggerMock = new Mock<ILogger<EncodingResultConsumer>>();

        // Setup IServiceScopeFactory to return a scope with our mock mediator
        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock
            .Setup(sp => sp.GetService(typeof(IMediator)))
            .Returns(_mediatorMock.Object);

        var scopeMock = new Mock<IServiceScope>();
        scopeMock.Setup(s => s.ServiceProvider).Returns(serviceProviderMock.Object);

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);

        // Setup options with a dummy connection string
        var options = Options.Create(new RabbitMqOptions
        {
            ConnectionString = "amqp://localhost:5672/%2f",
            QueueName = "encoding.results.catalog"
        });

        _consumer = new EncodingResultConsumer(
            scopeFactoryMock.Object,
            _loggerMock.Object,
            options);
    }

    [Fact]
    public async Task HandleMessage_CompletedStatus_SendsReadyCommand()
    {
        var message = CreateCompletedMessage();

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var handled = await _consumer.HandleMessageAsync(message, CancellationToken.None);

        Assert.True(handled);
        _mediatorMock.Verify(m => m.Send(
            It.Is<UpdateVideoStatusCommand>(cmd =>
                cmd.ContentId == "movie-123" &&
                cmd.VideoStatus == VideoStatus.Ready &&
                cmd.StreamingInfo != null),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task HandleMessage_CompletedStatus_MapsStreamingInfoCorrectly()
    {
        var message = CreateCompletedMessage();
        UpdateVideoStatusCommand? capturedCommand = null;

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<bool>, CancellationToken>((cmd, _) =>
                capturedCommand = cmd as UpdateVideoStatusCommand)
            .ReturnsAsync(true);

        await _consumer.HandleMessageAsync(message, CancellationToken.None);

        Assert.NotNull(capturedCommand);
        Assert.NotNull(capturedCommand!.StreamingInfo);

        var info = capturedCommand.StreamingInfo!;
        Assert.Equal(120, info.DurationSeconds);
        Assert.Equal("movie-123/manifest.m3u8", info.ManifestPath);
        Assert.Equal("movie-123/thumb_300x170.jpg", info.ThumbnailPath);
        Assert.Equal("movie-123/poster.jpg", info.PosterPath);
    }

    [Fact]
    public async Task HandleMessage_CompletedStatus_MapsQualityInfoCorrectly()
    {
        var message = CreateCompletedMessage();
        UpdateVideoStatusCommand? capturedCommand = null;

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<bool>, CancellationToken>((cmd, _) =>
                capturedCommand = cmd as UpdateVideoStatusCommand)
            .ReturnsAsync(true);

        await _consumer.HandleMessageAsync(message, CancellationToken.None);

        Assert.NotNull(capturedCommand?.StreamingInfo);
        var qualities = capturedCommand!.StreamingInfo!.AvailableQualities;
        Assert.Equal(2, qualities.Count);

        Assert.Equal("720p", qualities[0].Label);
        Assert.Equal(1280, qualities[0].Width);
        Assert.Equal(720, qualities[0].Height);
        Assert.Equal(2800, qualities[0].BitrateKbps);
        Assert.Equal(12, qualities[0].SegmentCount);

        Assert.Equal("1080p", qualities[1].Label);
        Assert.Equal(1920, qualities[1].Width);
        Assert.Equal(1080, qualities[1].Height);
        Assert.Equal(5000, qualities[1].BitrateKbps);
        Assert.Equal(15, qualities[1].SegmentCount);
    }

    // An exception here would retry a message that can never be applied.
    [Fact]
    public async Task HandleMessage_WhenCommandIsInvalid_ReturnsFalse()
    {
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ValidationException("Content ID is required."));

        Assert.False(await _consumer.HandleMessageAsync(CreateCompletedMessage(), CancellationToken.None));
    }

    [Fact]
    public async Task HandleMessage_FailedStatus_SendsErrorCommand()
    {
        var message = CreateFailedMessage();

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await _consumer.HandleMessageAsync(message, CancellationToken.None);

        _mediatorMock.Verify(m => m.Send(
            It.Is<UpdateVideoStatusCommand>(cmd =>
                cmd.ContentId == "movie-123" &&
                cmd.VideoStatus == VideoStatus.Error &&
                cmd.StreamingInfo == null),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task HandleMessage_UnknownStatus_ReturnsFalseWithoutCommand()
    {
        var message = new EncodingResultMessage
        {
            EventId = "evt-001",
            EventType = "encoding.job.unknown",
            ContentId = "movie-123",
            Status = "unknown_status",
            Outputs = new List<EncodingOutputMessage>(),
            CompletedAt = "2024-06-15T10:30:00Z"
        };

        var handled = await _consumer.HandleMessageAsync(message, CancellationToken.None);

        Assert.False(handled);
        _mediatorMock.Verify(m => m.Send(
            It.IsAny<UpdateVideoStatusCommand>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task HandleMessage_CompletedStatus_ParsesCompletedAtTimestamp()
    {
        var message = CreateCompletedMessage();
        message.CompletedAt = "2024-06-15T10:30:00Z";
        UpdateVideoStatusCommand? capturedCommand = null;

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<bool>, CancellationToken>((cmd, _) =>
                capturedCommand = cmd as UpdateVideoStatusCommand)
            .ReturnsAsync(true);

        await _consumer.HandleMessageAsync(message, CancellationToken.None);

        Assert.NotNull(capturedCommand?.StreamingInfo);
        Assert.Equal(
            new DateTime(2024, 6, 15, 10, 30, 0, DateTimeKind.Utc),
            capturedCommand!.StreamingInfo!.EncodedAt);
    }

    [Fact]
    public async Task HandleMessage_ContentNotFound_ReturnsFalse()
    {
        var message = CreateCompletedMessage();

        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var handled = await _consumer.HandleMessageAsync(message, CancellationToken.None);

        Assert.False(handled);
        _mediatorMock.Verify(m => m.Send(
            It.IsAny<UpdateVideoStatusCommand>(),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{\"eventId\":1,\"data\":{}}")]
    public async Task HandleMessage_WithInvalidJson_DeadLetters(string body)
    {
        var channel = new Mock<IChannel>();

        // An endless wait, so the test times out if the message is tried again.
        await _consumer
            .ProcessDeliveryAsync(channel.Object, Delivery(body), [Timeout.InfiniteTimeSpan], CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        channel.Verify(c => c.BasicNackAsync(7, false, false, It.IsAny<CancellationToken>()), Times.Once);
        channel.VerifyNoOtherCalls();
        _mediatorMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Retry_WhenAlwaysFailing_StopsAfterLimit()
    {
        var channel = new Mock<IChannel>();
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("MongoDB is not reachable"));

        await _consumer.ProcessDeliveryAsync(
            channel.Object, CompletedDelivery(), [TimeSpan.Zero, TimeSpan.Zero], CancellationToken.None);

        _mediatorMock.Verify(
            m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()), Times.Exactly(3));
        channel.Verify(c => c.BasicNackAsync(7, false, false, It.IsAny<CancellationToken>()), Times.Once);
        channel.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Retry_WhenNextTrySucceeds_Acks()
    {
        var channel = new Mock<IChannel>();
        _mediatorMock
            .SetupSequence(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("MongoDB is not reachable"))
            .ReturnsAsync(true);

        await _consumer.ProcessDeliveryAsync(
            channel.Object, CompletedDelivery(), [TimeSpan.Zero], CancellationToken.None);

        channel.Verify(c => c.BasicAckAsync(7, false, It.IsAny<CancellationToken>()), Times.Once);
        channel.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Retry_WhenShuttingDown_NeitherAcksNorNacks()
    {
        var channel = new Mock<IChannel>();
        using var shutdown = new CancellationTokenSource();
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<UpdateVideoStatusCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("MongoDB is not reachable"));

        var processing = _consumer.ProcessDeliveryAsync(
            channel.Object, CompletedDelivery(), [Timeout.InfiniteTimeSpan], shutdown.Token);
        await shutdown.CancelAsync();
        await processing.WaitAsync(TimeSpan.FromSeconds(5));

        channel.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("encoding.job.completed.json", "completed")]
    [InlineData("encoding.job.failed.json", "failed")]
    public void Parse_EnvelopeSample_Decodes(string sampleName, string status)
    {
        var message = EncodingResultConsumer.Parse(EventSamples.Read(sampleName));

        Assert.NotNull(message);
        Assert.Equal($"encoding.job.{status}", message.EventType);
        Assert.Equal("7b0f3d6e-4a51-4c7e-9a43-0d6c1f0c2b11", message.EventId);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", message.CorrelationId);
        Assert.Equal("encoding-service", message.Source);
        Assert.Equal("e5a1b2c3-0d4e-4f5a-8b6c-7d8e9f0a1b2c", message.JobId);
        Assert.Equal("65f1c0a2b3d4e5f601234567", message.ContentId);
        Assert.Equal(status, message.Status);
        Assert.Equal("2026-12-30T10:15:30Z", message.CompletedAt);

        if (status == "completed")
        {
            Assert.Equal(120, message.DurationSeconds);
            Assert.Equal(2800, Assert.Single(message.Outputs).BitrateKbps);
        }
        else
        {
            Assert.Equal("unsupported codec", message.ErrorMessage);
        }
    }

    [Fact]
    public void Parse_LegacyFlat_Decodes()
    {
        var message = EncodingResultConsumer.Parse("""
            {
              "event_id": "evt-001",
              "event_type": "encoding.job.completed",
              "correlation_id": "job-001",
              "job_id": "job-001",
              "content_id": "movie-123",
              "status": "completed",
              "outputs": [{ "quality": "720p", "bitrate_kbps": 2800 }],
              "duration_seconds": 120
            }
            """);

        Assert.NotNull(message);
        Assert.Equal("evt-001", message.EventId);
        Assert.Equal("job-001", message.CorrelationId);
        Assert.Equal("movie-123", message.ContentId);
        Assert.Equal("completed", message.Status);
        Assert.Equal(120, message.DurationSeconds);
        Assert.Equal(2800, Assert.Single(message.Outputs).BitrateKbps);
    }

    private static BasicDeliverEventArgs CompletedDelivery() =>
        Delivery(EventSamples.Read("encoding.job.completed.json"));

    private static BasicDeliverEventArgs Delivery(string body) => new(
        "consumer", 7, false, "encoding", "job.completed", new BasicProperties(), Encoding.UTF8.GetBytes(body));

    private static EncodingResultMessage CreateCompletedMessage() => new()
    {
        EventId = "evt-001",
        EventType = "encoding.job.completed",
        Timestamp = "2024-06-15T10:30:00Z",
        Source = "encoding-service",
        CorrelationId = "job-001",
        JobId = "job-001",
        ContentId = "movie-123",
        Status = "completed",
        DurationSeconds = 120,
        CompletedAt = "2024-06-15T10:30:00Z",
        Outputs = new List<EncodingOutputMessage>
        {
            new()
            {
                Quality = "720p",
                Width = 1280,
                Height = 720,
                BitrateKbps = 2800,
                SegmentCount = 12,
                PlaylistPath = "movie-123/720p/playlist.m3u8"
            },
            new()
            {
                Quality = "1080p",
                Width = 1920,
                Height = 1080,
                BitrateKbps = 5000,
                SegmentCount = 15,
                PlaylistPath = "movie-123/1080p/playlist.m3u8"
            }
        }
    };

    private static EncodingResultMessage CreateFailedMessage() => new()
    {
        EventId = "evt-002",
        EventType = "encoding.job.failed",
        Timestamp = "2024-06-15T10:30:00Z",
        Source = "encoding-service",
        CorrelationId = "job-001",
        JobId = "job-001",
        ContentId = "movie-123",
        Status = "failed",
        DurationSeconds = 0,
        ErrorMessage = "unsupported codec",
        CompletedAt = "2024-06-15T10:30:00Z",
        Outputs = new List<EncodingOutputMessage>()
    };
}
