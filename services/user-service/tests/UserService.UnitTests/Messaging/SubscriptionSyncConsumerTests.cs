using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using UserService.Application.Interfaces;
using UserService.Domain.Entities;
using UserService.Domain.Enums;
using UserService.Infrastructure.Messaging;
using UserService.Infrastructure.Options;
using Xunit;

namespace UserService.UnitTests.Messaging;

public class SubscriptionSyncConsumerTests
{
    private static readonly Guid SampleUserId = Guid.Parse("0a7d5b0e-3f2c-4c55-8a1f-6c1b2f9e4d77");

    private readonly Mock<IUserRepository> _repository = new();

    private SubscriptionSyncConsumer CreateConsumer()
    {
        var services = new ServiceCollection()
            .AddSingleton(_repository.Object)
            .BuildServiceProvider();

        return new SubscriptionSyncConsumer(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<SubscriptionSyncConsumer>.Instance,
            Microsoft.Extensions.Options.Options.Create(
                new RabbitMqOptions { ConnectionString = "amqp://localhost:5672/%2f" }));
    }

    private User GivenUser(SubscriptionTier role)
    {
        var user = new User { Id = SampleUserId, Role = role };
        _repository
            .Setup(r => r.GetByIdAsync(SampleUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        return user;
    }

    [Theory]
    [InlineData("subscription.created", "subscription.subscription.created.json", SubscriptionTier.Basic)]
    [InlineData("plan.changed", "subscription.plan.changed.json", SubscriptionTier.Premium)]
    [InlineData("subscription.expired", "subscription.subscription.expired.json", SubscriptionTier.Free)]
    public async Task HandleMessage_EnvelopePayload_UpdatesTier(
        string routingKey, string sample, SubscriptionTier expected)
    {
        var user = GivenUser(SubscriptionTier.Standard);

        await CreateConsumer().HandleMessageAsync(routingKey, EventSamples.Read(sample), CancellationToken.None);

        Assert.Equal(expected, user.Role);
        _repository.Verify(r => r.UpdateAsync(user, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleMessage_LegacyFlatPayload_UpdatesTier()
    {
        var user = GivenUser(SubscriptionTier.Free);
        var json = JsonSerializer.Serialize(new SubscriptionCreatedMessage(
            Guid.NewGuid(), SampleUserId, Guid.NewGuid(), "Premium", "Premium",
            DateTime.UtcNow, DateTime.UtcNow.AddDays(30)));

        await CreateConsumer().HandleMessageAsync("subscription.created", json, CancellationToken.None);

        Assert.Equal(SubscriptionTier.Premium, user.Role);
    }

    [Fact]
    public async Task HandleMessage_Cancelled_KeepsTier()
    {
        var user = GivenUser(SubscriptionTier.Premium);

        await CreateConsumer().HandleMessageAsync(
            "subscription.cancelled",
            EventSamples.Read("subscription.subscription.cancelled.json"),
            CancellationToken.None);

        Assert.Equal(SubscriptionTier.Premium, user.Role);
        _repository.Verify(r => r.UpdateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("Gold")]
    [InlineData("99")]
    [InlineData("Admin")]
    public async Task HandleMessage_UnknownTier_KeepsTier(string tier)
    {
        var user = GivenUser(SubscriptionTier.Basic);
        var message = JsonNode.Parse(EventSamples.Read("subscription.plan.changed.json"))!;
        message["data"]!["newTier"] = tier;

        await CreateConsumer().HandleMessageAsync("plan.changed", message.ToJsonString(), CancellationToken.None);

        Assert.Equal(SubscriptionTier.Basic, user.Role);
    }

    [Fact]
    public async Task HandleMessage_Admin_KeepsRole()
    {
        var user = GivenUser(SubscriptionTier.Admin);

        await CreateConsumer().HandleMessageAsync(
            "subscription.expired",
            EventSamples.Read("subscription.subscription.expired.json"),
            CancellationToken.None);

        Assert.Equal(SubscriptionTier.Admin, user.Role);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"userId\":\"abc\"}}")]
    public async Task HandleMessage_UnusableBody_ThrowsJsonException(string json)
    {
        var consumer = CreateConsumer();

        await Assert.ThrowsAnyAsync<JsonException>(
            () => consumer.HandleMessageAsync("subscription.created", json, CancellationToken.None));
    }
}
