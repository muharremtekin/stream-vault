using System.Reflection;
using CatalogService.Api.Controllers;
using CatalogService.Api.Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace CatalogService.UnitTests.Controllers;

public class AdminOnlyAttributeTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Premium")]
    [InlineData("admin")]
    public void OnAuthorization_WithoutAdminRole_ReturnsForbidden(string? role)
    {
        var context = CreateContext(role);

        new AdminOnlyAttribute().OnAuthorization(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    [Fact]
    public void OnAuthorization_WithAdminRole_Passes()
    {
        var context = CreateContext("Admin");

        new AdminOnlyAttribute().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void WriteActions_InEveryController_RequireAdmin()
    {
        var unprotected = typeof(MoviesController).Assembly.GetTypes()
            .Where(type => typeof(ControllerBase).IsAssignableFrom(type))
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(method => method.GetCustomAttributes<HttpMethodAttribute>()
                .Any(attribute => attribute.HttpMethods.Any(verb => verb is not ("GET" or "HEAD"))))
            .Where(method => method.GetCustomAttribute<AdminOnlyAttribute>() is null
                && method.DeclaringType!.GetCustomAttribute<AdminOnlyAttribute>() is null)
            .Select(method => $"{method.DeclaringType!.Name}.{method.Name}");

        Assert.Empty(unprotected);
    }

    private static AuthorizationFilterContext CreateContext(string? role)
    {
        var httpContext = new DefaultHttpContext();
        if (role is not null)
        {
            httpContext.Request.Headers["X-User-Role"] = role;
        }

        return new AuthorizationFilterContext(
            new ActionContext(httpContext, new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>());
    }
}
