using Plantry.Recipes.Application;

namespace Plantry.Web.Recipes;

public sealed class RecipeBrowseService(BrowseRecipesQuery query, ILogger<RecipeBrowseService> logger)
{
    public static RecipeBrowseScope ResolveScope(string? scope) =>
        string.Equals(scope, "all", StringComparison.OrdinalIgnoreCase)
            ? RecipeBrowseScope.All
            : RecipeBrowseScope.Plated;

    public async Task<BrowseRecipesResult> BrowseAsync(
        string? q, Guid? tagId, bool soon, string? sortBy, bool desc, string? scope, Guid? userId, CancellationToken ct)
    {
        var sort = sortBy?.ToLowerInvariant() switch
        {
            "cost"    => BrowseSort.Cost,
            "cooktime"  => BrowseSort.CookTime,
            "recent"  => BrowseSort.RecentlyAdded,
            "name"    => BrowseSort.Name,
            "rating"  => BrowseSort.Rating,
            _         => BrowseSort.Fulfillment,
        };

        // Default: Fulfillment descending (issue spec).
        var descending = sortBy is null || desc;

        var filter = new BrowseRecipesFilter(
            NameQuery: q,
            TagId: tagId,
            UseSoon: soon,
            Sort: sort,
            SortDescending: descending,
            Scope: ResolveScope(scope));

        var result = await query.ExecuteAsync(filter, userId, ct);
        logger.LogDebug("Loaded {Count} recipes in {Scope}.", result.Rows.Count, filter.Scope);
        return result;
    }
}
