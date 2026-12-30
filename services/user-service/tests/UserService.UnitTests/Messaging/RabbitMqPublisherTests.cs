using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using RabbitMQ.Client;
using UserService.Infrastructure.Options;
using UserService.Infrastructure.Messaging;
using Xunit;

namespace UserService.UnitTests.Messaging;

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

    [Fact]
    public async Task Publish_OnNewChannel_WaitsForConfirmAndRequiresQueue()
    {
        await CreatePublisher().PublishAsync("user.events", "content.rated", "{}");

        _connection.Verify(c => c.CreateChannelAsync(
            It.Is<CreateChannelOptions>(o =>
                o.PublisherConfirmationsEnabled && o.PublisherConfirmationTrackingEnabled),
            It.IsAny<CancellationToken>()), Times.Once);
        _channel.Verify(c => c.BasicPublishAsync(
            "user.events", "content.rated", true,
            It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Publish_WhenNeverConfirmed_ThrowsTimeout()
    {
        _channel
            .Setup(c => c.BasicPublishAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(),
                It.IsAny<BasicProperties>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string _, bool _, BasicProperties _, ReadOnlyMemory<byte> _, CancellationToken token) =>
                new ValueTask(Task.Delay(Timeout.Infinite, token)));

        var publish = CreatePublisher(TimeSpan.FromMilliseconds(20)).PublishAsync("user.events", "content.rated", "{}");

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => publish.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("did not confirm", exception.Message);
    }

    [Fact]
    public async Task Publish_AfterChannelClosed_DeclaresExchangeAgain()
    {
        var publisher = CreatePublisher();
        await publisher.PublishAsync("user.events", "content.rated", "{}");
        _channel.Setup(c => c.IsOpen).Returns(false);

        await publisher.PublishAsync("user.events", "content.rated", "{}");

        Assert.Equal(2, _channel.Invocations.Count(i => i.Method.Name == nameof(IChannel.ExchangeDeclareAsync)));
    }
}
