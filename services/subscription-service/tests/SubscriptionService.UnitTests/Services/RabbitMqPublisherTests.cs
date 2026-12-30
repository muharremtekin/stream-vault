using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using SubscriptionService.Infrastructure.Options;
using SubscriptionService.Infrastructure.Services;
using Xunit;

namespace SubscriptionService.UnitTests.Services;

public class RabbitMqPublisherTests
{
    private readonly Mock<IConnection> _connection = new();
    private readonly Mock<IChannel> _channel = new();

    public RabbitMqPublisherTests()
    {
        _connection.Setup(c => c.IsOpen).Returns(true);
        _connection
            .Setup(c => c.CreateChannelAsync(It.IsAny<CreateChannelOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(_channel.Object);
        _channel.Setup(c => c.IsOpen).Returns(true);
    }

    private RabbitMqPublisher CreatePublisher(TimeSpan? publishTimeout = null) => new(
        Microsoft.Extensions.Options.Options.Create(new RabbitMqOptions()),
        NullLogger<RabbitMqPublisher>.Instance,
        _connection.Object,
        publishTimeout ?? TimeSpan.FromSeconds(5));

    // Renewal events have no queue, so requiring one would dead-letter them in the outbox.
    [Fact]
    public async Task Publish_OnNewChannel_WaitsForConfirmWithoutRequiringQueue()
    {
        await CreatePublisher().PublishAsync("subscription.events", "subscription.renewed", "{}");

        _connection.Verify(c => c.CreateChannelAsync(
            It.Is<CreateChannelOptions>(o =>
                o.PublisherConfirmationsEnabled && o.PublisherConfirmationTrackingEnabled),
            It.IsAny<CancellationToken>()), Times.Once);
        _channel.Verify(c => c.BasicPublishAsync(
            "subscription.events", "subscription.renewed", false,
            It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Publish_WhenNeverConfirmed_ThrowsTimeout()
    {
        NeverConfirm();

        var publish = CreatePublisher(TimeSpan.FromMilliseconds(20)).PublishAsync("subscription.events", "subscription.renewed", "{}");

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => publish.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("did not confirm", exception.Message);
    }

    [Fact]
    public async Task Publish_AfterChannelClosed_DeclaresExchangeAgain()
    {
        var publisher = CreatePublisher();
        await publisher.PublishAsync("subscription.events", "subscription.renewed", "{}");
        _channel.Setup(c => c.IsOpen).Returns(false);

        await publisher.PublishAsync("subscription.events", "subscription.renewed", "{}");

        Assert.Equal(2, _channel.Invocations.Count(i => i.Method.Name == nameof(IChannel.ExchangeDeclareAsync)));
    }

    // A blocked broker does not answer the declare, so it gets no second copy of the event.
    [Fact]
    public async Task Publish_AfterTimeout_DeclaresExchangeBeforeTheNextCopy()
    {
        NeverConfirm();
        var publisher = CreatePublisher(TimeSpan.FromMilliseconds(20));

        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<TimeoutException>(() => publisher.PublishAsync("subscription.events", "subscription.renewed", "{}"));
        }

        Assert.Equal(2, _channel.Invocations.Count(i => i.Method.Name == nameof(IChannel.ExchangeDeclareAsync)));
    }

    private void NeverConfirm() =>
        _channel
            .Setup(c => c.BasicPublishAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string _, bool _, BasicProperties _, ReadOnlyMemory<byte> _, CancellationToken token) =>
                new ValueTask(Task.Delay(Timeout.Infinite, token)));
}
