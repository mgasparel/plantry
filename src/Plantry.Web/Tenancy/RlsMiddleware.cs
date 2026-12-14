using Plantry.Infrastructure;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Tenancy;

/// <summary>Arm PostgreSQL RLS and the EF filters together before handling the request.</summary>
public sealed class RlsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, TenantContext tenant, PlantryDbContext db)
    {
        if (context.User.Identity?.IsAuthenticated == true &&
            HouseholdIdClaims.TryResolve(context.User) is { } household)
        {
            tenant.Set(household.Value);
            db.SetHouseholdId(household.Value);
        }

        await next(context);
    }
}

public static class RlsMiddlewareExtensions
{
    public static IApplicationBuilder UseRls(this IApplicationBuilder app) =>
        app.UseMiddleware<RlsMiddleware>();
}
