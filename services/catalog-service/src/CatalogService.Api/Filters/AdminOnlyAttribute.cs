using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CatalogService.Api.Filters;

/// <summary>
/// Allows the action only for the Admin role. The gateway validates the token and
/// sets X-User-Role, so the header is not checked against a token again here.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AdminOnlyAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (context.HttpContext.Request.Headers["X-User-Role"] == "Admin")
        {
            return;
        }

        context.Result = new ObjectResult(new
        {
            status = StatusCodes.Status403Forbidden,
            error = "Forbidden",
            message = "Admin access required.",
            timestamp = DateTime.UtcNow
        })
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }
}
