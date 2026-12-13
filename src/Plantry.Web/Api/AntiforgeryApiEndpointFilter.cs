using Microsoft.AspNetCore.Antiforgery;

namespace Plantry.Web.Api;

/// <summary>
/// Validates ASP.NET Core antiforgery tokens on state-changing <c>/api/v1/*</c> requests while
/// keeping <see cref="AntiforgeryOptions.HeaderName"/> at its default (<c>RequestVerificationToken</c>)
/// so legacy Razor/htmx/island callers keep working unchanged during the ADR-025 strangler-fig migration.
/// The SPA sends <c>X-CSRF-TOKEN</c>; this filter accepts <c>X-CSRF-TOKEN</c> (copying it into
/// <c>RequestVerificationToken</c> if absent) and delegates verification to <see cref="IAntiforgery"/>.
/// </summary>
internal sealed class AntiforgeryApiEndpointFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public const string SpaHeaderName = "X-CSRF-TOKEN";
    public const string LegacyHeaderName = "RequestVerificationToken";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (IsSafeMethod(http.Request.Method))
            return await next(context);

        if (!http.Request.Headers.ContainsKey(LegacyHeaderName)
            && http.Request.Headers.TryGetValue(SpaHeaderName, out var spaToken)
            && !string.IsNullOrWhiteSpace(spaToken))
        {
            http.Request.Headers[LegacyHeaderName] = spaToken;
        }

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
