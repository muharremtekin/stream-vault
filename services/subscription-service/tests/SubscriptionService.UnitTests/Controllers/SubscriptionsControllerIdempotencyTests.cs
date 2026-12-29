using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SubscriptionService.Api.Controllers;
using SubscriptionService.Application.Commands.ChangePlan;
using SubscriptionService.Application.Commands.CreateSubscription;
using Xunit;

namespace SubscriptionService.UnitTests.Controllers;

public class SubscriptionsControllerIdempotencyTests
{
    private readonly Mock<IMediator> _mediator = new();

    [Theory]
    [InlineData("key-1", "key-1")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task CreateSubscription_IdempotencyKeyHeader_IsPassedToCommand(string? header, string? expected)
    {
        var controller = CreateController(header);

        await controller.CreateSubscription(
            new CreateSubscriptionRequest(Guid.NewGuid(), "4242424242424242"), CancellationToken.None);

        var command = (CreateSubscriptionCommand)_mediator.Invocations.Single().Arguments[0];
        command.IdempotencyKey.Should().Be(expected);
    }

    [Fact]
    public async Task ChangePlan_IdempotencyKeyHeader_IsPassedToCommand()
    {
        var controller = CreateController("key-1");

        await controller.ChangePlan(
            new ChangePlanRequest(Guid.NewGuid(), "4242424242424242"), CancellationToken.None);

        var command = (ChangePlanCommand)_mediator.Invocations.Single().Arguments[0];
        command.IdempotencyKey.Should().Be("key-1");
    }

    private SubscriptionsController CreateController(string? idempotencyKey)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();
        if (idempotencyKey is not null)
            httpContext.Request.Headers["Idempotency-Key"] = idempotencyKey;

        return new SubscriptionsController(_mediator.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }
}
