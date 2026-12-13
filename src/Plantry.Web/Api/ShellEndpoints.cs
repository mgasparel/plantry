using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Housekeeping;

namespace Plantry.Web.Api;

internal static class ShellEndpoints
{
    public static RouteGroupBuilder MapShellEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/shell")
            .WithTags("Shell")
            .RequireAuthorization();

        group.MapGet("/nav-status", GetNavStatusAsync)
            .WithName("GetShellNavStatus")
            .Produces<ShellNavStatusResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return group;
    }

    private static async Task<IResult> GetNavStatusAsync(
        ITenantContext tenant,
        ITidyUpBadgeCache badgeCache,
        TidyUpBadgeRefresher badgeRefresher,
        IWebHostEnvironment env,
        CancellationToken ct)
    {
        var tidyUpCount = 0;
        if (tenant.HouseholdId is { } hid)
        {
            var householdId = HouseholdId.From(hid);
            var snapshot = await badgeCache.TryGetAsync(householdId, ct);
            tidyUpCount = snapshot?.Count ?? 0;

            if ((snapshot is null || !snapshot.IsFresh) && !env.IsEnvironment("Testing"))
                await badgeRefresher.RequestRefreshAsync(householdId, ct);
        }

        return TypedResults.Ok(new ShellNavStatusResponse(tidyUpCount));
    }
}

public sealed record ShellNavStatusResponse(int TidyUpCount);
