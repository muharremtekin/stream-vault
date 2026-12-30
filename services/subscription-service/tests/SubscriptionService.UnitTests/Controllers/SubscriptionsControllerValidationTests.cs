using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using FluentValidation;
using SubscriptionService.Api.Controllers;
using SubscriptionService.Api.Middleware;
using SubscriptionService.Application.Behaviors;
using SubscriptionService.Application.Interfaces;
using Xunit;

namespace SubscriptionService.UnitTests.Controllers;

public class SubscriptionsControllerValidationTests
{
    // Passes the Luhn check, so only the length rule rejects it.
    private const string ShortCardNumber = "0000000000";
    private const string ValidCardNumber = "4242424242424242";

    [Fact]
    public async Task CreateSubscription_WithShortCardNumber_ReturnsBadRequest()
    {
        var (status, body) = await SendAsync(controller => controller.CreateSubscription(
            new CreateSubscriptionRequest(Guid.NewGuid(), ShortCardNumber), CancellationToken.None));

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        Assert.DoesNotContain(ShortCardNumber, body);
    }

    [Fact]
    public async Task ChangePlan_WithShortCardNumber_ReturnsBadRequest()
    {
        var (status, body) = await SendAsync(controller => controller.ChangePlan(
            new ChangePlanRequest(Guid.NewGuid(), ShortCardNumber), CancellationToken.None));

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        Assert.DoesNotContain(ShortCardNumber, body);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(101, 0)]
    [InlineData(20, -1)]
    public async Task GetPaymentHistory_WithPagingOutOfRange_ReturnsBadRequest(int limit, int offset)
    {
        var (status, _) = await SendAsync(controller => controller.GetPaymentHistory(limit, offset));

        Assert.Equal(StatusCodes.Status400BadRequest, status);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("change")]
    public async Task Post_WithTooLongIdempotencyKey_ReturnsBadRequest(string endpoint)
    {
        var (status, body) = await SendAsync(
            controller => endpoint == "create"
                ? controller.CreateSubscription(
                    new CreateSubscriptionRequest(Guid.NewGuid(), ValidCardNumber), CancellationToken.None)
                : controller.ChangePlan(
                    new ChangePlanRequest(Guid.NewGuid(), ValidCardNumber), CancellationToken.None),
            idempotencyKey: new string('k', 129));

        Assert.Equal(StatusCodes.Status400BadRequest, status);
        // A missing handler dependency also answers 400, so check which rule rejected it.
        Assert.Contains("Idempotency-Key must be at most", body);
    }

    // No handler dependency is registered: a request that gets past validation ends in 500.
    private static async Task<(int Status, string Body)> SendAsync(
        Func<SubscriptionsController, Task<IActionResult>> action,
        string? idempotencyKey = null)
    {
        var assembly = typeof(IPlanRepository).Assembly;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssembly(assembly);
        await using var provider = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-User-Id"] = Guid.NewGuid().ToString();
        httpContext.Response.Body = new MemoryStream();
        if (idempotencyKey is not null)
            httpContext.Request.Headers["Idempotency-Key"] = idempotencyKey;

        var controller = new SubscriptionsController(provider.GetRequiredService<IMediator>())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        var middleware = new ExceptionHandlingMiddleware(
            async _ => await action(controller),
            NullLogger<ExceptionHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(httpContext);

        httpContext.Response.Body.Position = 0;
        using var reader = new StreamReader(httpContext.Response.Body);
        return (httpContext.Response.StatusCode, await reader.ReadToEndAsync());
    }
}
