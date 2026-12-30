using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SubscriptionService.Api.Middleware;
using SubscriptionService.Domain.Exceptions;
using Xunit;

namespace SubscriptionService.UnitTests.Middleware;

public class ExceptionHandlingMiddlewareTests
{
    public static TheoryData<Exception> Conflicts => new()
    {
        new ActiveSubscriptionExistsException(),
        new IdempotencyConflictException(),
        new SubscriptionCancelledException("cancelled")
    };

    [Theory]
    [MemberData(nameof(Conflicts))]
    public async Task InvokeAsync_Conflict_Returns409(Exception exception)
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw exception,
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }
}
