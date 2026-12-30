using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using CatalogService.Api.Middleware;
using Xunit;

namespace CatalogService.UnitTests.Middleware;

public class ExceptionHandlingMiddlewareTests
{
    [Theory]
    [InlineData(true, StatusCodes.Status499ClientClosedRequest)]
    [InlineData(false, StatusCodes.Status500InternalServerError)]
    public async Task InvokeAsync_OperationCanceled_Returns499OnlyWhenTheClientLeft(bool clientLeft, int expected)
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationCanceledException(),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(clientLeft) };
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(expected);
    }
}
