using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Plantry.Infrastructure;
using Plantry.Pantry.Domain;
using Plantry.Pantry.Infrastructure;
using Plantry.Recipes.Application;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Infrastructure;

public static class CookStockRegistration
{
    /// <summary>
    /// The current cook protocol commits inventory independently, then saves all line statuses.
    /// Reusing the caller's tracker would flush the previous line's status during the next stock
    /// save and could enlist unrelated changes in its rollback. Use the same model and interceptor
    /// in a separate unit of work until cook switches to one transaction (ADR-026 phase 5b).
    /// </summary>
    public static IServiceCollection AddCookStockWrites(this IServiceCollection services)
    {
        services.AddKeyedScoped<PlantryDbContext>(typeof(CookLineDriver), (sp, _) =>
        {
            var context = new PlantryDbContext(sp.GetRequiredService<DbContextOptions<PlantryDbContext>>());
            context.SetHouseholdId(sp.GetRequiredService<ITenantContext>().HouseholdId ?? Guid.Empty);
            return context;
        });
        services.AddKeyedScoped<IProductStockRepository>(typeof(CookLineDriver), (sp, key) =>
            ActivatorUtilities.CreateInstance<ProductStockRepository>(
                sp, sp.GetRequiredKeyedService<PlantryDbContext>(key)));
        return services;
    }
}
