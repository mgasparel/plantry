using Microsoft.Extensions.DependencyInjection;
using Plantry.Planning.Application;

namespace Plantry.Planning.Infrastructure;

public static class PlanningReaderRegistration
{
    public static IServiceCollection AddPlanningReaders(this IServiceCollection services)
    {
        services.AddScoped<IRecipeReadModel, RecipeReadModelAdapter>();
        services.AddScoped<IMealPlanCatalogProductReader, MealPlanCatalogProductReaderAdapter>();
        services.AddScoped<IRecentMealHistoryReader, RecentMealHistoryReaderAdapter>();
        return services;
    }
}
