using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Plantry.Web.Tenancy;

namespace Plantry.Tests.Web.Infrastructure;

/// <summary>
/// Test authentication scheme for the L4 WebApplicationFactory harness. The real app authenticates via the
/// Identity application cookie; here we stub it so a request arrives already authenticated as a chosen
/// household — the production <see cref="RlsMiddleware"/> then reads the <c>household_id</c> claim and arms the
/// scoped <c>TenantContext</c> exactly as it does in prod, so the household-scoping boundary is exercised for
/// real (not bypassed).
///
/// A request is authenticated iff it carries the <see cref="HouseholdHeader"/> header; its value becomes the
/// household_id claim. No header → no principal → the <c>[Authorize]</c> page redirects to the login path, which
/// is the unauthenticated-boundary assertion.
/// </summary>
public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";

    /// <summary>Per-request header carrying the household id to authenticate as.</summary>
    public const string HouseholdHeader = "X-Test-Household";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(HouseholdHeader, out var values) || values.Count == 0)
            return Task.FromResult(AuthenticateResult.NoResult());

        var ticket = new AuthenticationTicket(Principal(values.ToString()), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    // Mint a real antiforgery cookie/request-token pair for the same principal the test
    // authentication scheme will use, without requiring an Identity database.
    public static string CsrfToken(IServiceProvider services, HttpClient client)
    {
        using var scope = services.CreateScope();
        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = Principal(client.DefaultRequestHeaders.GetValues(HouseholdHeader).Single())
        };
        var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
        var cookie = context.Response.Headers.SetCookie.Single()!.Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return tokens.RequestToken!;
    }

    private static ClaimsPrincipal Principal(string householdId)
    {

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-0000000000aa"),
            new Claim(HouseholdIdClaims.ClaimType, householdId),
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        return new ClaimsPrincipal(identity);
    }
}
