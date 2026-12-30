using CatalogService.Application.Events;
using CatalogService.Application.Interfaces;
using CatalogService.Domain.Entities;
using CatalogService.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Xunit;

namespace CatalogService.UnitTests.Messaging;

public class OutboxProcessorTests
{
    private readonly Mock<IOutboxRepository> _repository = new();
    private readonly Mock<IEventPublisher> _publisher = new();

    private OutboxProcessor CreateProcessor() => new(
        new ServiceCollection().AddSingleton(_repository.Object).BuildServiceProvider(),
        _publisher.Object,
        NullLogger<OutboxProcessor>.Instance);

    private void GivenMessages(params OutboxMessage[] messages) =>
        _repository
            .Setup(r => r.GetUnprocessedAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(messages.ToList());

    private void GivenPublishFails(Exception exception) =>
        _publisher
            .Setup(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(exception);

    public static TheoryData<Exception> ConnectionFailures => new()
    {
        new BrokerUnreachableException(new IOException("connection refused")),
        new AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 320, "CONNECTION_FORCED")),
        new TimeoutException("no confirm")
    };

    [Theory]
    [MemberData(nameof(ConnectionFailures))]
    public async Task ProcessOutbox_WhenBrokerDown_DoesNotConsumeRetries(Exception failure)
    {
        GivenMessages(new OutboxMessage { EventType = "first" }, new OutboxMessage { EventType = "second" });
        GivenPublishFails(failure);

        await CreateProcessor().ProcessOutboxMessagesAsync(CancellationToken.None);

        // The cycle stops at the first message and changes nothing.
        _publisher.Verify(p => p.PublishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _repository.Verify(r => r.GetUnprocessedAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
        _repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(3, 16)]
    [InlineData(8, 300)]
    public async Task ProcessOutbox_WhenPublishFails_WaitsLongerBeforeNextTry(int retryCount, int delaySeconds)
    {
        var message = new OutboxMessage { EventType = "content.created", RetryCount = retryCount };
        GivenMessages(message);
        GivenPublishFails(new PublishException(1, isReturn: true));
        var earliest = DateTime.UtcNow.AddSeconds(delaySeconds);

        await CreateProcessor().ProcessOutboxMessagesAsync(CancellationToken.None);

        var latest = DateTime.UtcNow.AddSeconds(delaySeconds);
        _repository.Verify(r => r.IncrementRetryAsync(
            message.Id,
            It.IsAny<string>(),
            It.Is<DateTime>(next => next >= earliest && next <= latest),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessOutbox_WhenLastTryFails_DeadLettersAndContinues()
    {
        var failing = new OutboxMessage { EventType = "failing", RetryCount = 9 };
        var next = new OutboxMessage { EventType = "next" };
        GivenMessages(failing, next);
        _publisher
            .Setup(p => p.PublishAsync("failing", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new PublishException(1, isReturn: false));

        await CreateProcessor().ProcessOutboxMessagesAsync(CancellationToken.None);

        _repository.Verify(r => r.MarkAsDeadLetterAsync(failing.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        _repository.Verify(r => r.MarkAsProcessedAsync(next.Id, It.IsAny<CancellationToken>()), Times.Once);
    }
}
