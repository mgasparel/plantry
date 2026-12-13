using Microsoft.AspNetCore.Mvc;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Catalog;
using Plantry.Web.Pages.Catalog.Products;

namespace Plantry.Web.Api;

internal static class CatalogEndpoints
{
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/catalog")
            .WithTags("Catalog")
            .RequireAuthorization();

        // ── Search ────────────────────────────────────────────────────────────
        group.MapGet("/search", SearchProductsAsync)
            .WithName("GetCatalogSearch")
            .Produces<CatalogSearchResponse>(StatusCodes.Status200OK);

        // ── Units ─────────────────────────────────────────────────────────────
        group.MapGet("/units", ListUnitsAsync)
            .WithName("GetCatalogUnits")
            .Produces<CatalogUnitsResponse>(StatusCodes.Status200OK);

        group.MapPost("/units", CreateUnitAsync)
            .WithName("PostCatalogUnit")
            .Produces<CatalogUnitDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPatch("/units/{id:guid}", UpdateUnitAsync)
            .WithName("PatchCatalogUnit")
            .Produces<CatalogUnitDto>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // ── Categories ────────────────────────────────────────────────────────
        group.MapGet("/categories", ListCategoriesAsync)
            .WithName("GetCatalogCategories")
            .Produces<CatalogCategoriesResponse>(StatusCodes.Status200OK);

        group.MapPost("/categories", CreateCategoryAsync)
            .WithName("PostCatalogCategory")
            .Produces<CatalogCategoryDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/categories/{id:guid}", UpdateCategoryAsync)
            .WithName("PutCatalogCategory")
            .Produces<CatalogCategoryDto>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/categories/order", ReorderCategoriesAsync)
            .WithName("PutCatalogCategoriesOrder")
            .Produces<CatalogCategoriesResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/categories/{id:guid}", ArchiveCategoryAsync)
            .WithName("DeleteCatalogCategory")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // ── Locations ─────────────────────────────────────────────────────────
        group.MapGet("/locations", ListLocationsAsync)
            .WithName("GetCatalogLocations")
            .Produces<CatalogLocationsResponse>(StatusCodes.Status200OK);

        group.MapPost("/locations", CreateLocationAsync)
            .WithName("PostCatalogLocation")
            .Produces<CatalogLocationDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/locations/{id:guid}", ArchiveLocationAsync)
            .WithName("DeleteCatalogLocation")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // ── Products ──────────────────────────────────────────────────────────
        group.MapGet("/products/meta", GetProductFormMetaAsync)
            .WithName("GetCatalogProductMeta")
            .Produces<CatalogProductFormMetaResponse>(StatusCodes.Status200OK);

        group.MapPost("/products", CreateProductAsync)
            .WithName("PostCatalogProduct")
            .Produces<CatalogProductCreatedResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/products/{id:guid}", GetProductDetailAsync)
            .WithName("GetCatalogProduct")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/products/{id:guid}", UpdateProductAsync)
            .WithName("PutCatalogProduct")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/products/{id:guid}/archive", ArchiveProductAsync)
            .WithName("PostCatalogProductArchive")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/unarchive", UnarchiveProductAsync)
            .WithName("PostCatalogProductUnarchive")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/variants", AddVariantAsync)
            .WithName("PostCatalogProductVariant")
            .Produces<CatalogProductCreatedResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/products/{id:guid}/make-variant", MakeVariantAsync)
            .WithName("PostCatalogProductMakeVariant")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/products/{id:guid}/detach", DetachProductAsync)
            .WithName("PostCatalogProductDetach")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/skus", AddSkuAsync)
            .WithName("PostCatalogProductSku")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/products/{id:guid}/skus/{skuId:guid}", RemoveSkuAsync)
            .WithName("DeleteCatalogProductSku")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/conversions", AddConversionAsync)
            .WithName("PostCatalogProductConversion")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/conversions/{conversionId:guid}/promote", PromoteConversionAsync)
            .WithName("PostCatalogProductConversionPromote")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/products/{id:guid}/conversions/{conversionId:guid}", RemoveConversionAsync)
            .WithName("DeleteCatalogProductConversion")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/substitutions", AddSubstitutionAsync)
            .WithName("PostCatalogProductSubstitution")
            .Produces<CatalogSubstitutionUpsertResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/products/{id:guid}/substitutions/{substitutionId:guid}", RemoveSubstitutionAsync)
            .WithName("DeleteCatalogProductSubstitution")
            .Produces<CatalogProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return group;
    }

    // ── Search ────────────────────────────────────────────────────────────────

    private static async Task<IResult> SearchProductsAsync(
        [FromQuery] string? q,
        [FromQuery] Guid? excludeId,
        [FromQuery] bool? stockableOnly,
        [FromQuery] string? mode,
        [FromQuery] int? limit,
        IProductRepository products,
        IUnitRepository units,
        CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 20, 1, 50);
        var active = await products.ListActiveAsync(ct);
        var unitCodesById = (await units.ListAsync(ct)).ToDictionary(u => u.Id.Value, u => u.Code);

        IEnumerable<Product> candidates = active;
        if (excludeId is { } excluded)
            candidates = candidates.Where(p => p.Id.Value != excluded);
        if (stockableOnly == true)
            candidates = candidates.Where(p => !p.IsParent);

        var candidateList = candidates.ToList();
        var byId = candidateList.ToDictionary(p => p.Id.Value);

        List<CatalogSearchProductDto> results;
        if (string.IsNullOrWhiteSpace(q))
        {
            results = candidateList
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Take(take)
                .Select(p => ToSearchDto(p, unitCodesById, score: null, rankLabel: null))
                .ToList();
        }
        else if (string.Equals(mode, "contains", StringComparison.OrdinalIgnoreCase))
        {
            var term = q.Trim();
            results = candidateList
                .Where(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Take(take)
                .Select(p => ToSearchDto(p, unitCodesById, score: null, rankLabel: null))
                .ToList();
        }
        else
        {
            var term = q.Trim();
            var ranked = ProductNameMatcher.Rank(
                candidateList.Select(p => (p.Id.Value, p.Name)),
                term);

            results = [];
            var seen = new HashSet<Guid>();
            for (var i = 0; i < ranked.Count && results.Count < take; i++)
            {
                var hit = ranked[i];
                if (byId.TryGetValue(hit.Id, out var product) && seen.Add(hit.Id))
                {
                    results.Add(ToSearchDto(
                        product,
                        unitCodesById,
                        hit.Score,
                        ProductNameMatcher.RankLabel(hit.Score, i == 0)));
                }
            }

            if (!string.Equals(mode, "fuzzy", StringComparison.OrdinalIgnoreCase) && results.Count < take)
            {
                foreach (var product in candidateList
                             .Where(p => !seen.Contains(p.Id.Value)
                                 && p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                             .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (results.Count >= take) break;
                    results.Add(ToSearchDto(product, unitCodesById, score: null, rankLabel: null));
                }
            }
        }

        return TypedResults.Ok(new CatalogSearchResponse(results));
    }

    private static CatalogSearchProductDto ToSearchDto(
        Product p,
        Dictionary<Guid, string> unitCodesById,
        double? score,
        string? rankLabel) =>
        new(
            p.Id.Value,
            p.Name,
            p.DefaultUnitId.Value,
            unitCodesById.GetValueOrDefault(p.DefaultUnitId.Value, "?"),
            p.CategoryId?.Value,
            p.DefaultLocationId?.Value,
            p.IsParent,
            p.IsVariant,
            p.TrackStock,
            p.IsArchived,
            score,
            rankLabel);

    // ── Units ─────────────────────────────────────────────────────────────────

    private static async Task<IResult> ListUnitsAsync(IUnitRepository units, CancellationToken ct)
    {
        var all = await units.ListAsync(ct);
        var items = all
            .OrderBy(u => u.Dimension)
            .ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToUnitDto)
            .ToList();
        return TypedResults.Ok(new CatalogUnitsResponse(items));
    }

    private static async Task<IResult> CreateUnitAsync(
        [FromBody] CreateUnitRequest request,
        IUnitRepository units,
        ITenantContext tenant,
        ILogger<CreateUnitCommand> logger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Trim().Length > 20)
            errors["code"] = ["Code is required and must be at most 20 characters."];
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100)
            errors["name"] = ["Name is required and must be at most 100 characters."];
        if (!Enum.TryParse<Dimension>(request.Dimension, ignoreCase: true, out var dimension))
            errors["dimension"] = ["Dimension must be Mass, Volume, or Count."];
        var factor = dimension == Dimension.Count ? 1m : request.FactorToBase;
        if (factor < 0.000001m)
            errors["factorToBase"] = ["Factor to base unit must be positive."];

        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var cmd = new CreateUnitCommand(
            request.Code.Trim(),
            request.Name.Trim(),
            dimension,
            factor,
            isBase: false,
            units,
            tenant,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var created = await units.FindAsync(result.Value, ct);
        return TypedResults.Created($"/api/v1/catalog/units/{result.Value.Value}", ToUnitDto(created!));
    }

    private static async Task<IResult> UpdateUnitAsync(
        Guid id,
        [FromBody] UpdateUnitRequest request,
        IUnitRepository units,
        ITenantContext tenant,
        ILogger<SetDisplayStyleCommand> styleLogger,
        ILogger<SetUnitSystemCommand> systemLogger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        DisplayStyle? parsedStyle = null;
        UnitSystem? parsedSystem = null;

        if (request.DisplayStyle is not null)
        {
            if (Enum.TryParse<DisplayStyle>(request.DisplayStyle, ignoreCase: true, out var style))
                parsedStyle = style;
            else
                errors["displayStyle"] = ["DisplayStyle must be Decimal or Fraction."];
        }

        if (request.UnitSystem is not null)
        {
            if (Enum.TryParse<UnitSystem>(request.UnitSystem, ignoreCase: true, out var system))
                parsedSystem = system;
            else
                errors["unitSystem"] = ["UnitSystem must be Unspecified, Metric, or UsCustomary."];
        }

        if (parsedStyle is null && parsedSystem is null && errors.Count == 0)
            errors["body"] = ["Provide displayStyle or unitSystem."];

        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var unitId = UnitId.From(id);
        if (parsedStyle is { } s)
        {
            var res = await new SetDisplayStyleCommand(unitId, s, units, tenant, styleLogger).ExecuteAsync(ct);
            if (res.IsFailure) return MapCatalogError(res.Error);
        }

        if (parsedSystem is { } sys)
        {
            var res = await new SetUnitSystemCommand(unitId, sys, units, tenant, systemLogger).ExecuteAsync(ct);
            if (res.IsFailure) return MapCatalogError(res.Error);
        }

        var updated = await units.FindAsync(unitId, ct);
        if (updated is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Unit not found.", "not_found");

        return TypedResults.Ok(ToUnitDto(updated));
    }

    private static CatalogUnitDto ToUnitDto(Unit u) =>
        new(
            u.Id.Value,
            u.Code,
            u.Name,
            u.Dimension.ToString(),
            u.FactorToBase,
            u.IsBase,
            u.DisplayStyle.ToString(),
            u.UnitSystem.ToString());

    // ── Categories ────────────────────────────────────────────────────────────

    private static async Task<IResult> ListCategoriesAsync(
        [FromQuery] string? sort,
        ICategoryRepository categories,
        CancellationToken ct)
    {
        var active = await categories.ListActiveAsync(ct);
        var sorted = ApplyCategorySort(active, sort);
        return TypedResults.Ok(new CatalogCategoriesResponse(
            sorted.Select(ToCategoryDto).ToList(),
            IsSortedCategoryRequest(sort)));
    }

    private static async Task<IResult> CreateCategoryAsync(
        [FromBody] CreateCategoryRequest request,
        ICategoryRepository categories,
        ITenantContext tenant,
        ILogger<CreateCategoryCommand> logger,
        CancellationToken ct)
    {
        var errors = ValidateCategoryInput(request.Name, request.DefaultDueDays);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var existing = await categories.ListActiveAsync(ct);
        var nextSortOrder = existing.Count == 0 ? 0 : existing.Max(c => c.SortOrder) + 10;

        var cmd = new CreateCategoryCommand(
            request.Name.Trim(),
            request.DefaultDueDays,
            nextSortOrder,
            categories,
            tenant,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var created = await categories.FindAsync(result.Value, ct);
        return TypedResults.Created($"/api/v1/catalog/categories/{result.Value.Value}", ToCategoryDto(created!));
    }

    private static async Task<IResult> UpdateCategoryAsync(
        Guid id,
        [FromBody] UpdateCategoryRequest request,
        ICategoryRepository categories,
        ILogger<UpdateCategoryCommand> logger,
        CancellationToken ct)
    {
        var errors = ValidateCategoryInput(request.Name, request.DefaultDueDays);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var categoryId = CategoryId.From(id);
        var existing = await categories.FindAsync(categoryId, ct);
        if (existing is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Category not found.", "not_found");

        var cmd = new UpdateCategoryCommand(
            categoryId,
            request.Name.Trim(),
            request.DefaultDueDays,
            request.SortOrder ?? existing.SortOrder,
            categories,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await categories.FindAsync(categoryId, ct);
        return TypedResults.Ok(ToCategoryDto(updated!));
    }

    private static async Task<IResult> ReorderCategoriesAsync(
        [FromBody] ReorderCategoriesRequest request,
        ICategoryRepository categories,
        CancellationToken ct)
    {
        if (IsSortedCategoryRequest(request.Sort))
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Reordering disabled in sorted view",
                "Drag reordering is disabled in sorted views. Your persisted manual order is unchanged.",
                "reorder_disabled_when_sorted");
        }

        if (request.Ids is null || request.Ids.Count == 0)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["ids"] = ["Provide at least one category ID."],
            });
        }

        var orderedIds = request.Ids.Select(CategoryId.From).ToList();
        var result = await new ReorderCategoriesCommand(orderedIds, categories).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var refreshed = await categories.ListActiveAsync(ct);
        return TypedResults.Ok(new CatalogCategoriesResponse(
            refreshed.Select(ToCategoryDto).ToList(),
            IsSorted: false));
    }

    private static async Task<IResult> ArchiveCategoryAsync(
        Guid id,
        ICategoryRepository categories,
        IClock clock,
        CancellationToken ct)
    {
        var result = await new ArchiveCategoryCommand(CategoryId.From(id), categories, clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);
        return TypedResults.NoContent();
    }

    private static Dictionary<string, string[]> ValidateCategoryInput(string? name, int? defaultDueDays)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100)
            errors["name"] = ["Name is required and must be at most 100 characters."];
        if (defaultDueDays is < 0 or > 3650)
            errors["defaultDueDays"] = ["Default expiry days must be between 0 and 3650."];
        return errors;
    }

    private static bool IsSortedCategoryRequest(string? sort) =>
        sort is "name" or "name-desc" or "expiry" or "expiry-desc";

    private static IReadOnlyList<Category> ApplyCategorySort(IReadOnlyList<Category> active, string? sort) =>
        sort switch
        {
            "name" => active.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.SortOrder).ToList(),
            "name-desc" => active.OrderByDescending(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.SortOrder).ToList(),
            "expiry" => active.OrderBy(c => c.DefaultDueDays ?? int.MaxValue).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            "expiry-desc" => active.OrderByDescending(c => c.DefaultDueDays ?? int.MaxValue).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => active.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(),
        };

    private static CatalogCategoryDto ToCategoryDto(Category c) =>
        new(c.Id.Value, c.Name, c.DefaultDueDays, c.SortOrder, c.IsArchived);

    // ── Locations ─────────────────────────────────────────────────────────────

    private static async Task<IResult> ListLocationsAsync(ILocationRepository locations, CancellationToken ct)
    {
        var active = await locations.ListActiveAsync(ct);
        var items = active
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToLocationDto)
            .ToList();
        return TypedResults.Ok(new CatalogLocationsResponse(items));
    }

    private static async Task<IResult> CreateLocationAsync(
        [FromBody] CreateLocationRequest request,
        ILocationRepository locations,
        ITenantContext tenant,
        ILogger<CreateLocationCommand> logger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100)
            errors["name"] = ["Name is required and must be at most 100 characters."];
        if (!Enum.TryParse<LocationType>(request.Type, ignoreCase: true, out var locationType))
            errors["type"] = ["Type must be Ambient or Frozen."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var cmd = new CreateLocationCommand(request.Name.Trim(), locationType, locations, tenant, logger);
        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var created = await locations.FindAsync(result.Value, ct);
        return TypedResults.Created($"/api/v1/catalog/locations/{result.Value.Value}", ToLocationDto(created!));
    }

    private static async Task<IResult> ArchiveLocationAsync(
        Guid id,
        ILocationRepository locations,
        IClock clock,
        CancellationToken ct)
    {
        var result = await new ArchiveLocationCommand(LocationId.From(id), locations, clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);
        return TypedResults.NoContent();
    }

    private static CatalogLocationDto ToLocationDto(Location l) =>
        new(l.Id.Value, l.Name, l.Type.ToString(), l.IsArchived);

    // ── Products ──────────────────────────────────────────────────────────────

    private static async Task<IResult> GetProductFormMetaAsync(
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        CancellationToken ct)
    {
        var allUnits = UnitQueries.OrderForDropdown(await units.ListAsync(ct))
            .Select(ToUnitDto)
            .ToList();
        var activeCategories = (await categories.ListActiveAsync(ct))
            .Select(ToCategoryDto)
            .ToList();
        var activeLocations = (await locations.ListActiveAsync(ct))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToLocationDto)
            .ToList();

        return TypedResults.Ok(new CatalogProductFormMetaResponse(allUnits, activeCategories, activeLocations));
    }

    private static async Task<IResult> CreateProductAsync(
        [FromBody] CreateProductRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IClock clock,
        ITenantContext tenant,
        ILogger<CreateProductCommand> logger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            errors["name"] = ["Name is required and must be at most 200 characters."];
        if (request.DefaultUnitId == Guid.Empty)
            errors["defaultUnitId"] = ["Select a default unit."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var cmd = new CreateProductCommand(
            request.Name.Trim(),
            request.DefaultUnitId,
            request.CategoryId,
            request.DefaultLocationId,
            products,
            units,
            categories,
            locations,
            clock,
            tenant,
            request.TrackStock ?? true,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        return TypedResults.Created(
            $"/api/v1/catalog/products/{result.Value.Value}",
            new CatalogProductCreatedResponse(result.Value.Value));
    }

    private static async Task<IResult> GetProductDetailAsync(
        Guid id,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var payload = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return payload is null
            ? ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found")
            : TypedResults.Ok(payload);
    }

    private static async Task<IResult> UpdateProductAsync(
        Guid id,
        [FromBody] UpdateProductRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        ILogger<UpdateProductCommand> logger,
        CancellationToken ct)
    {
        var productId = ProductId.From(id);
        var entity = await products.FindAsync(productId, ct);
        if (entity is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            errors["name"] = ["Name is required and must be at most 200 characters."];
        if (request.DefaultUnitId == Guid.Empty)
            errors["defaultUnitId"] = ["Select a default unit."];
        if (request.DefaultDueDays is < 0 or > 3650)
            errors["defaultDueDays"] = ["Default expiry days must be between 0 and 3650."];
        if (request.DefaultDueDaysAfterOpening is < 0 or > 3650)
            errors["defaultDueDaysAfterOpening"] = ["Expiry after opening days must be between 0 and 3650."];

        ProductExpiryMode? freezingMode = null;
        if (request.AfterFreezingMode is not null)
        {
            if (Enum.TryParse<ProductExpiryMode>(request.AfterFreezingMode, ignoreCase: true, out var parsed))
                freezingMode = parsed;
            else
                errors["afterFreezingMode"] = ["Select a valid expiry policy."];
        }

        ProductExpiryMode? thawingMode = null;
        if (request.AfterThawingMode is not null)
        {
            if (Enum.TryParse<ProductExpiryMode>(request.AfterThawingMode, ignoreCase: true, out var parsed))
                thawingMode = parsed;
            else
                errors["afterThawingMode"] = ["Select a valid expiry policy."];
        }

        var afterFreezing = ProductExpiryModeMapper.ResolvePostedPolicy(
            entity, freezingMode, request.DefaultDueDaysAfterFreezing, thawing: false);
        if (!afterFreezing.IsValid && !errors.ContainsKey(afterFreezing.FieldErrorKey!))
            errors[afterFreezing.FieldErrorKey!] = [afterFreezing.ErrorMessage!];

        var afterThawing = ProductExpiryModeMapper.ResolvePostedPolicy(
            entity, thawingMode, request.DefaultDueDaysAfterThawing, thawing: true);
        if (!afterThawing.IsValid && !errors.ContainsKey(afterThawing.FieldErrorKey!))
            errors[afterThawing.FieldErrorKey!] = [afterThawing.ErrorMessage!];

        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var cmd = new UpdateProductCommand(
            productId,
            request.Name.Trim(),
            request.DefaultUnitId,
            request.CategoryId,
            request.DefaultLocationId,
            request.DefaultDueDays,
            request.DefaultDueDaysAfterOpening,
            afterFreezing.Days,
            afterThawing.Days,
            request.TrackStock,
            request.IsProduced,
            products,
            units,
            categories,
            locations,
            clock,
            logger: logger,
            neverExpiresAfterFreezing: afterFreezing.Never,
            neverExpiresAfterThawing: afterThawing.Never);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> ArchiveProductAsync(
        Guid id,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var result = await new ArchiveProductCommand(ProductId.From(id), products, clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> UnarchiveProductAsync(
        Guid id,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var result = await new UnarchiveProductCommand(ProductId.From(id), products, clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> AddVariantAsync(
        Guid id,
        [FromBody] AddVariantRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        IClock clock,
        ITenantContext tenant,
        ILogger<CreateVariantCommand> logger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            errors["name"] = ["Variant name is required and must be at most 200 characters."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var productId = ProductId.From(id);
        var currentProduct = await products.FindAsync(productId, ct);
        if (currentProduct is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        if (!currentProduct.IsParent && !currentProduct.IsVariant && tenant.HouseholdId is { } hid)
        {
            var stock = await stocks.FindAsync(HouseholdId.From(hid), id, ct);
            if (stock is not null && stock.ActiveLotsFefo().Any())
            {
                return ApiProblem.Create(
                    StatusCodes.Status409Conflict,
                    "Product holds stock",
                    "This product currently holds stock. Remove all stock lots before adding a variant (stock migration is not yet supported).",
                    "product_holds_stock");
            }
        }

        var cmd = new CreateVariantCommand(
            productId,
            request.Name.Trim(),
            request.DefaultUnitId,
            request.CategoryId,
            request.DefaultLocationId,
            products,
            units,
            categories,
            locations,
            clock,
            tenant,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        return TypedResults.Created(
            $"/api/v1/catalog/products/{result.Value.Value}",
            new CatalogProductCreatedResponse(result.Value.Value));
    }

    private static async Task<IResult> MakeVariantAsync(
        Guid id,
        [FromBody] MakeVariantRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        ILogger<MakeVariantCommand> logger,
        CancellationToken ct)
    {
        if (request.ParentProductId == Guid.Empty)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["parentProductId"] = ["Select a parent product."],
            });
        }

        var cmd = new MakeVariantCommand(
            ProductId.From(id),
            ProductId.From(request.ParentProductId),
            products,
            clock,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> DetachProductAsync(
        Guid id,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var result = await new DetachProductFromParentCommand(ProductId.From(id), products, clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> AddSkuAsync(
        Guid id,
        [FromBody] AddSkuRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        ILogger<AddSkuCommand> logger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Label) || request.Label.Trim().Length > 200)
            errors["label"] = ["Label is required and must be at most 200 characters."];
        if (request.SizeQuantity is <= 0)
            errors["sizeQuantity"] = ["Size quantity must be positive when provided."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var cmd = new AddSkuCommand(
            ProductId.From(id),
            request.Label.Trim(),
            request.SizeQuantity,
            request.SizeUnitId,
            products,
            units,
            clock,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Created($"/api/v1/catalog/products/{id}", updated!);
    }

    private static async Task<IResult> RemoveSkuAsync(
        Guid id,
        Guid skuId,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var result = await new RemoveSkuCommand(
            ProductId.From(id),
            ProductSkuId.From(skuId),
            products,
            clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> AddConversionAsync(
        Guid id,
        [FromBody] AddConversionRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        DeferredUnitGapRunner deferredUnitGapRunner,
        IClock clock,
        ITenantContext tenant,
        ILogger<AddConversionCommand> logger,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.FromUnitId == Guid.Empty)
            errors["fromUnitId"] = ["Select a from-unit."];
        if (request.ToUnitId == Guid.Empty)
            errors["toUnitId"] = ["Select a to-unit."];
        if (request.Factor <= 0)
            errors["factor"] = ["Factor must be positive."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var cmd = new AddConversionCommand(
            ProductId.From(id),
            request.FromUnitId,
            request.ToUnitId,
            request.Factor,
            products,
            units,
            clock,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        await deferredUnitGapRunner.TryApplyAsync(id, ct);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Created($"/api/v1/catalog/products/{id}#conversions", updated!);
    }

    private static async Task<IResult> PromoteConversionAsync(
        Guid id,
        Guid conversionId,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        DeferredUnitGapRunner deferredUnitGapRunner,
        IClock clock,
        ITenantContext tenant,
        ILogger<PromoteConversionCommand> logger,
        CancellationToken ct)
    {
        var cmd = new PromoteConversionCommand(
            ProductId.From(id),
            ProductConversionId.From(conversionId),
            products,
            clock,
            logger);

        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        await deferredUnitGapRunner.TryApplyAsync(id, ct);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> RemoveConversionAsync(
        Guid id,
        Guid conversionId,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        IClock clock,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var result = await new RemoveConversionCommand(
            ProductId.From(id),
            ProductConversionId.From(conversionId),
            products,
            clock).ExecuteAsync(ct);
        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    private static async Task<IResult> AddSubstitutionAsync(
        Guid id,
        [FromBody] AddSubstitutionRequest request,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        ISubstitutionRepository substitutionRepository,
        IClock clock,
        ITenantContext tenant,
        ILogger<CreateSubstitution> logger,
        CancellationToken ct)
    {
        if (await products.FindAsync(ProductId.From(id), ct) is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        var errors = new Dictionary<string, string[]>();
        if (request.Direction is not ("in" or "out"))
            errors["direction"] = ["Direction must be 'in' or 'out'."];
        if (request.OtherProductId == Guid.Empty)
            errors["otherProductId"] = ["Select the other product."];
        if (request.ThisQuantity <= 0)
            errors["thisQuantity"] = ["Amount must be positive."];
        if (request.ThisUnitId == Guid.Empty)
            errors["thisUnitId"] = ["Select a unit for this product."];
        if (request.OtherQuantity <= 0)
            errors["otherQuantity"] = ["Amount must be positive."];
        if (request.OtherUnitId == Guid.Empty)
            errors["otherUnitId"] = ["Select a unit for the other product."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var isIncoming = request.Direction == "in";
        var targetProductId = isIncoming ? id : request.OtherProductId;
        var targetQuantity = isIncoming ? request.ThisQuantity : request.OtherQuantity;
        var targetUnitId = isIncoming ? request.ThisUnitId : request.OtherUnitId;
        var substituteProductId = isIncoming ? request.OtherProductId : id;
        var substituteQuantity = isIncoming ? request.OtherQuantity : request.ThisQuantity;
        var substituteUnitId = isIncoming ? request.OtherUnitId : request.ThisUnitId;

        var cmd = new CreateSubstitution(substitutionRepository, tenant, clock, logger);
        var result = await cmd.ExecuteAsync(
            new CreateSubstitutionCommand(
                targetProductId, targetQuantity, targetUnitId,
                substituteProductId, substituteQuantity, substituteUnitId),
            ct);

        if (result.IsFailure)
            return MapCatalogError(result.Error);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(new CatalogSubstitutionUpsertResponse(result.Value, updated!));
    }

    private static async Task<IResult> RemoveSubstitutionAsync(
        Guid id,
        Guid substitutionId,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        ISubstitutionRepository substitutionRepository,
        ILogger<DeleteSubstitution> logger,
        ITenantContext tenant,
        CancellationToken ct)
    {
        if (await products.FindAsync(ProductId.From(id), ct) is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        var cmd = new DeleteSubstitution(substitutionRepository, logger);
        await cmd.ExecuteAsync(new DeleteSubstitutionCommand(SubstitutionId.From(substitutionId)), ct);

        var updated = await BuildProductDetailResponseAsync(
            id, products, units, categories, locations, stocks, queries, expiryDefaults, substitutionViews, tenant, ct);
        return TypedResults.Ok(updated!);
    }

    // ── Shared builders & error mapping ───────────────────────────────────────

    private static async Task<CatalogProductDetailResponse?> BuildProductDetailResponseAsync(
        Guid id,
        IProductRepository products,
        IUnitRepository units,
        ICategoryRepository categories,
        ILocationRepository locations,
        IProductStockRepository stocks,
        ProductQueryService queries,
        IHouseholdExpiryDefaultsReader expiryDefaults,
        ProductSubstitutionViewBuilder substitutionViews,
        ITenantContext tenant,
        CancellationToken ct)
    {
        var productId = ProductId.From(id);
        var detail = await queries.FindDetailAsync(productId, ct);
        if (detail is null) return null;

        var entity = await products.FindAsync(productId, ct);
        if (entity is null) return null;

        var hasPantryStock = tenant.HouseholdId is { } hid
            && await stocks.FindAsync(HouseholdId.From(hid), id, ct) is not null;

        var parent = entity.ParentProductId is { } parentId
            ? await products.FindAsync(parentId, ct)
            : null;
        var householdExpiry = await expiryDefaults.GetDefaultsAsync(ct);

        var inheritedFreezing = ExpiryDefaultResolver.ResolveAfterFreezing(entity, parent, householdExpiry.AfterFreezing);
        var inheritedThawing = ExpiryDefaultResolver.ResolveAfterThawing(entity, parent, householdExpiry.AfterThawing);

        var freezingPolicy = ProductExpiryModeMapper.BuildExpiryPolicyEditor(
            entity, inheritedFreezing, householdExpiry.AfterFreezing,
            selectedMode: null, entity.DefaultDueDaysAfterFreezing, thawing: false);
        var thawingPolicy = ProductExpiryModeMapper.BuildExpiryPolicyEditor(
            entity, inheritedThawing, householdExpiry.AfterThawing,
            selectedMode: null, entity.DefaultDueDaysAfterThawing, thawing: true);

        var allUnits = UnitQueries.OrderForDropdown(await units.ListAsync(ct))
            .Select(ToUnitDto)
            .ToList();

        var categoryOptions = (await categories.ListActiveAsync(ct))
            .Select(c => new CatalogOptionDto(c.Id.Value, c.Name, IsArchived: false))
            .ToList();
        if (entity.CategoryId is { } catId && categoryOptions.All(o => o.Id != catId.Value)
            && await categories.FindAsync(catId, ct) is { } archivedCat)
        {
            categoryOptions.Insert(0, new CatalogOptionDto(archivedCat.Id.Value, $"{archivedCat.Name} (archived)", IsArchived: true));
        }

        var locationOptions = (await locations.ListActiveAsync(ct))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => new CatalogOptionDto(l.Id.Value, l.Name, IsArchived: false))
            .ToList();
        if (entity.DefaultLocationId is { } locId && locationOptions.All(o => o.Id != locId.Value)
            && await locations.FindAsync(locId, ct) is { } archivedLoc)
        {
            locationOptions.Insert(0, new CatalogOptionDto(archivedLoc.Id.Value, $"{archivedLoc.Name} (archived)", IsArchived: true));
        }

        var activeProducts = await products.ListActiveAsync(ct);
        var parentOptions = activeProducts
            .Where(p => p.Id != productId && !p.IsVariant)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new CatalogOptionDto(p.Id.Value, p.Name, IsArchived: false))
            .ToList();

        var substitutions = await substitutionViews.ListForProductAsync(id, ct);

        return new CatalogProductDetailResponse(
            entity.Id.Value,
            entity.Name,
            entity.CategoryId?.Value,
            detail.CategoryName,
            entity.DefaultUnitId.Value,
            detail.DefaultUnitCode,
            entity.DefaultLocationId?.Value,
            detail.DefaultLocationName,
            entity.DefaultDueDays,
            entity.DefaultDueDaysAfterOpening,
            entity.DefaultDueDaysAfterFreezing,
            entity.DefaultDueDaysAfterThawing,
            entity.TrackStock,
            entity.IsProduced,
            entity.IsArchived,
            entity.IsParent,
            entity.IsVariant,
            entity.ParentProductId?.Value,
            detail.ParentName,
            hasPantryStock,
            ToExpiryPolicyDto(freezingPolicy),
            ToExpiryPolicyDto(thawingPolicy),
            detail.Variants.Select(v => new CatalogProductVariantDto(v.Id.Value, v.Name)).ToList(),
            detail.Skus.Select(s => new CatalogProductSkuDto(s.Id.Value, s.Label, s.SizeQuantity, s.SizeUnitCode)).ToList(),
            detail.Conversions.Select(c => new CatalogProductConversionDto(
                c.Id.Value, c.FromUnitCode, c.ToUnitCode, c.Factor, c.IsAiSuggested)).ToList(),
            substitutions.Select(s => new CatalogProductSubstitutionDto(
                s.Id, s.IsIncoming, s.OtherProductId, s.OtherProductName, s.PrimaryText, s.RatioText)).ToList(),
            allUnits,
            categoryOptions,
            locationOptions,
            parentOptions);
    }

    private static CatalogExpiryPolicyDto ToExpiryPolicyDto(ExpiryPolicyEditorViewModel vm) =>
        new(
            vm.Mode.ToString(),
            vm.IsVariant,
            vm.HouseholdDays,
            vm.LocalDays,
            vm.InheritedNever,
            vm.InheritedDays,
            vm.EffectiveNever,
            vm.EffectiveDays);

    private static IResult MapCatalogError(Error error)
    {
        if (error == Error.NotFound)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", error.Description, "not_found");
        if (error == Error.Unauthorized)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", error.Description, "unauthorized");

        var code = error.Code;
        if (code is "Catalog.DuplicateUnitCode"
            or "Catalog.DuplicateCategoryName"
            or "Catalog.DuplicateLocationName"
            or "Catalog.DuplicateProductName"
            or "Catalog.MaxVariantDepthExceeded")
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Conflict",
                error.Description,
                ToSnakeCaseCode(code));
        }

        return ApiProblem.Create(
            StatusCodes.Status400BadRequest,
            "Invalid request",
            error.Description,
            ToSnakeCaseCode(code));
    }

    private static string ToSnakeCaseCode(string code) =>
        code.Replace('.', '_').ToLowerInvariant();
}

public sealed record CatalogSearchResponse(IReadOnlyList<CatalogSearchProductDto> Items);

public sealed record CatalogSearchProductDto(
    Guid Id,
    string Name,
    Guid DefaultUnitId,
    string DefaultUnitCode,
    Guid? CategoryId,
    Guid? DefaultLocationId,
    bool IsParent,
    bool IsVariant,
    bool TrackStock,
    bool IsArchived,
    double? Score,
    string? RankLabel);

public sealed record CatalogUnitsResponse(IReadOnlyList<CatalogUnitDto> Units);

public sealed record CatalogUnitDto(
    Guid Id,
    string Code,
    string Name,
    string Dimension,
    decimal FactorToBase,
    bool IsBase,
    string DisplayStyle,
    string UnitSystem);

public sealed record CreateUnitRequest(
    string Code,
    string Name,
    string Dimension,
    decimal FactorToBase);

public sealed record UpdateUnitRequest(
    string? DisplayStyle,
    string? UnitSystem);

public sealed record CatalogCategoriesResponse(
    IReadOnlyList<CatalogCategoryDto> Categories,
    bool IsSorted);

public sealed record CatalogCategoryDto(
    Guid Id,
    string Name,
    int? DefaultDueDays,
    int SortOrder,
    bool IsArchived);

public sealed record CreateCategoryRequest(string Name, int? DefaultDueDays);

public sealed record UpdateCategoryRequest(string Name, int? DefaultDueDays, int? SortOrder);

public sealed record ReorderCategoriesRequest(IReadOnlyList<Guid> Ids, string? Sort = null);

public sealed record CatalogLocationsResponse(IReadOnlyList<CatalogLocationDto> Locations);

public sealed record CatalogLocationDto(
    Guid Id,
    string Name,
    string Type,
    bool IsArchived);

public sealed record CreateLocationRequest(string Name, string Type);

public sealed record CatalogProductFormMetaResponse(
    IReadOnlyList<CatalogUnitDto> Units,
    IReadOnlyList<CatalogCategoryDto> Categories,
    IReadOnlyList<CatalogLocationDto> Locations);

public sealed record CreateProductRequest(
    string Name,
    Guid DefaultUnitId,
    Guid? CategoryId,
    Guid? DefaultLocationId,
    bool? TrackStock);

public sealed record CatalogProductCreatedResponse(Guid Id);

public sealed record CatalogOptionDto(Guid Id, string Name, bool IsArchived);

public sealed record CatalogExpiryPolicyDto(
    string Mode,
    bool IsVariant,
    int HouseholdDays,
    int? LocalDays,
    bool InheritedNever,
    int? InheritedDays,
    bool EffectiveNever,
    int? EffectiveDays);

public sealed record CatalogProductVariantDto(Guid Id, string Name);

public sealed record CatalogProductSkuDto(
    Guid Id,
    string Label,
    decimal? SizeQuantity,
    string? SizeUnitCode);

public sealed record CatalogProductConversionDto(
    Guid Id,
    string FromUnitCode,
    string ToUnitCode,
    decimal Factor,
    bool IsAiSuggested);

public sealed record CatalogProductSubstitutionDto(
    Guid Id,
    bool IsIncoming,
    Guid OtherProductId,
    string OtherProductName,
    string PrimaryText,
    string RatioText);

public sealed record CatalogProductDetailResponse(
    Guid Id,
    string Name,
    Guid? CategoryId,
    string? CategoryName,
    Guid DefaultUnitId,
    string DefaultUnitCode,
    Guid? DefaultLocationId,
    string? DefaultLocationName,
    int? DefaultDueDays,
    int? DefaultDueDaysAfterOpening,
    int? DefaultDueDaysAfterFreezing,
    int? DefaultDueDaysAfterThawing,
    bool TrackStock,
    bool IsProduced,
    bool IsArchived,
    bool IsParent,
    bool IsVariant,
    Guid? ParentProductId,
    string? ParentName,
    bool HasPantryStock,
    CatalogExpiryPolicyDto FreezingPolicy,
    CatalogExpiryPolicyDto ThawingPolicy,
    IReadOnlyList<CatalogProductVariantDto> Variants,
    IReadOnlyList<CatalogProductSkuDto> Skus,
    IReadOnlyList<CatalogProductConversionDto> Conversions,
    IReadOnlyList<CatalogProductSubstitutionDto> Substitutions,
    IReadOnlyList<CatalogUnitDto> Units,
    IReadOnlyList<CatalogOptionDto> CategoryOptions,
    IReadOnlyList<CatalogOptionDto> LocationOptions,
    IReadOnlyList<CatalogOptionDto> ParentOptions);

public sealed record UpdateProductRequest(
    string Name,
    Guid DefaultUnitId,
    Guid? CategoryId,
    Guid? DefaultLocationId,
    int? DefaultDueDays,
    int? DefaultDueDaysAfterOpening,
    string? AfterFreezingMode,
    int? DefaultDueDaysAfterFreezing,
    string? AfterThawingMode,
    int? DefaultDueDaysAfterThawing,
    bool TrackStock,
    bool IsProduced);

public sealed record AddVariantRequest(
    string Name,
    Guid? DefaultUnitId,
    Guid? CategoryId,
    Guid? DefaultLocationId);

public sealed record MakeVariantRequest(Guid ParentProductId);

public sealed record AddSkuRequest(
    string Label,
    decimal? SizeQuantity,
    Guid? SizeUnitId);

public sealed record AddConversionRequest(
    Guid FromUnitId,
    Guid ToUnitId,
    decimal Factor);

public sealed record AddSubstitutionRequest(
    string Direction,
    Guid OtherProductId,
    decimal ThisQuantity,
    Guid ThisUnitId,
    decimal OtherQuantity,
    Guid OtherUnitId);

public sealed record CatalogSubstitutionUpsertResponse(
    bool ReplacedExisting,
    CatalogProductDetailResponse Product);
