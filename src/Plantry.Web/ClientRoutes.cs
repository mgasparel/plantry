using Plantry.Web.Dev;

namespace Plantry.Web;

internal static class ClientRoutes
{
    // Restrict document fallback to real screens. A missing API, retired URL or static
    // asset must keep its HTTP status instead of returning the SPA document.
    private static readonly string[] Screens =
    [
        "/", "/login", "/register", "/join", "/privacy", "/access-denied", "/today",
        "/recipes", "/recipes/new", "/recipes/{id:guid}", "/recipes/{id:guid}/edit",
        "/recipes/{id:guid}/cook", "/meal-plan", "/shopping", "/deals", "/deals/review",
        "/intake", "/intake/upload", "/intake/manual", "/intake/history",
        "/intake/session/{id:guid}", "/intake/done/{id:guid}", "/intake/review/{id:guid}",
        "/pantry", "/pantry/products/{id:guid}", "/pantry/products/detail/{id:guid}",
        "/pantry/take-stock", "/pantry/take-stock/no-location",
        "/pantry/take-stock/walk/{id:guid}", "/pantry/take-stock/{id:guid}",
        "/tidy-up", "/catalog", "/catalog/units", "/catalog/categories", "/catalog/locations",
        "/catalog/products", "/catalog/products/create", "/catalog/products/{id:guid}",
        "/settings", "/settings/members", "/settings/currency", "/settings/tags",
        "/settings/meal-slots", "/settings/preferences", "/settings/meal-planning",
        "/settings/pantry", "/settings/expiry", "/settings/ai", "/settings/stores",
        "/settings/stores-and-deals"
    ];

    public static void MapClientRoutes(this WebApplication app)
    {
        foreach (var screen in Screens)
        {
            app.MapFallbackToFile(screen, "spa/index.html");
            app.MapGet("/app" + screen, (HttpRequest request) =>
            {
                request.Path.StartsWithSegments("/app", out var rest);
                var path = rest.HasValue ? rest.ToUriComponent() : "/";
                return TypedResults.LocalRedirect(path + request.QueryString);
            }).ExcludeFromDescription();
        }

        // Conventional Index URLs were also routable as bookmarks.
        foreach (var path in new[] { "/Today", "/Catalog", "/Catalog/Categories", "/Catalog/Locations",
                                    "/Catalog/Products", "/Catalog/Units", "/Deals", "/Pantry",
                                    "/Recipes", "/Settings", "/Shopping" })
            Redirect(path + "/Index", path.ToLowerInvariant());
        Redirect("/Index", "/");
        Redirect("/MealPlan/Index", "/meal-plan");
        Redirect("/Account/Login", "/login");
        Redirect("/Account/Register", "/register");
        Redirect("/Account/Join", "/join");
        Redirect("/Account/AccessDenied", "/access-denied");
        Redirect("/MealPlan", "/meal-plan");
        Redirect("/TidyUp", "/tidy-up");
        Redirect("/Pantry/TakeStock", "/pantry/take-stock");
        Redirect("/Settings/MealSlots", "/settings/meal-slots");
        Redirect("/Settings/MealPlanning", "/settings/meal-planning");
        Redirect("/Settings/StoresAndDeals", "/settings/stores-and-deals");
        Redirect("/Recipes/Edit", "/recipes/new");

        if (app.Environment.IsDevelopment())
        {
            Redirect("/Dev", "/dev/endpoints");
            app.MapFallbackToFile("/dev/endpoints", "spa/index.html");
            app.MapGet("/Dev/Registry", (DevEndpointRegistry registry) => registry.Endpoints)
                .ExcludeFromDescription();
        }

        void Redirect(string legacy, string target) =>
            app.MapGet(legacy, (HttpRequest request) => TypedResults.LocalRedirect(target + request.QueryString))
                .ExcludeFromDescription();
    }
}
