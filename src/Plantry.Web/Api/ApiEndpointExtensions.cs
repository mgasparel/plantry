namespace Plantry.Web.Api;

internal static class ApiEndpointExtensions
{
    public static WebApplication MapPlantryApi(this WebApplication app)
    {
        var v1 = app.MapGroup("/api/v1")
            .WithGroupName("v1")
            .AddEndpointFilter<AntiforgeryApiEndpointFilter>();

        v1.MapAuthEndpoints();
        v1.MapShellEndpoints();
        v1.MapTidyUpEndpoints();
        v1.MapCatalogEndpoints();
        v1.MapSettingsEndpoints();
        v1.MapTodayEndpoints();
        v1.MapPantryEndpoints();
        v1.MapShoppingEndpoints();
        v1.MapDealsEndpoints();
        v1.MapTakeStockEndpoints();
        v1.MapIntakeEndpoints();
        v1.MapRecipeEndpoints();
        v1.MapMealPlanEndpoints();

        return app;
    }
}
