using Microsoft.AspNetCore.Antiforgery;

namespace Plantry.Web.Api;

/// <summary>Validates the session CSRF token for all mutating API requests.</summary>
internal sealed class AntiforgeryApiEndpointFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public const string SpaHeaderName = "X-CSRF-TOKEN";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (IsSafeMethod(http.Request.Method))
            return await next(context);

        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return ApiProblem.Create(
                StatusCodes.Status400BadRequest,
                "Invalid antiforgery token",
                "Missing or invalid CSRF token. Refresh session and retry.",
                "invalid_csrf_token");
        }

        return await next(context);
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method)
        || HttpMethods.IsHead(method)
        || HttpMethods.IsOptions(method)
        || HttpMethods.IsTrace(method);
}
