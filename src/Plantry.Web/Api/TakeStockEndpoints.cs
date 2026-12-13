using System.Security.Claims;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Pages.Pantry.TakeStock;
using Plantry.Web.Pages.Shared;
using Plantry.Web.Pantry;

namespace Plantry.Web.Api;

internal static class TakeStockEndpoints
{
    public static RouteGroupBuilder MapTakeStockEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/take-stock")
            .WithTags("TakeStock")
            .RequireAuthorization();

        group.MapGet("/locations", GetLocationsAsync)
            .WithName("GetTakeStockLocations")
            .Produces<TakeStockLocationsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/locations/{locationId:guid}", GetWalkAsync)
            .WithName("GetTakeStockWalk")
            .Produces<TakeStockWalkResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/products/search", SearchProductsAsync)
            .WithName("SearchTakeStockProducts")
            .Produces<TakeStockProductSearchResponse>(StatusCodes.Status200OK);

        group.MapGet("/locations/{locationId:guid}/products/{productId:guid}/lots", ListLotsAsync)
            .WithName("ListTakeStockLots")
            .Produces<TakeStockLotsResponse>(StatusCodes.Status200OK);

        group.MapPut("/locations/{locationId:guid}/products/{productId:guid}/lots", SaveLotsAsync)
            .WithName("SaveTakeStockLots")
            .Produces<SaveTakeStockLotsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/locations/{locationId:guid}/counts", SaveCountsAsync)
            .WithName("SaveTakeStockCounts")
            .Produces<SaveTakeStockCountsResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/locations/{locationId:guid}/complete", CompleteLocationAsync)
            .WithName("CompleteTakeStockLocation")
            .Produces<CompleteTakeStockResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        group.MapPost("/locations/{locationId:guid}/items", AddItemAsync)
            .WithName("AddTakeStockItem")
            .Produces<AddTakeStockItemResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/locations/{locationId:guid}/conversions", AddConversionAsync)
            .WithName("AddTakeStockConversion")
            .Produces<AddTakeStockConversionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/no-location", GetNoLocationAsync)
            .WithName("GetTakeStockNoLocation")
            .Produces<TakeStockNoLocationResponse>(StatusCodes.Status200OK);

        group.MapPost("/no-location", SaveNoLocationAsync)
            .WithName("SaveTakeStockNoLocation")
            .Produces<SaveTakeStockNoLocationResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        return group;
    }

    private static async Task<IResult> GetLocationsAsync(
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var data = await takeStock.GetLocationsAsync(ct);
        return TypedResults.Ok(new TakeStockLocationsResponse(
            data.Locations
                .Select(l => new TakeStockLocationDto(
                    l.LocationId,
                    l.LocationName,
                    l.LastCountedAt,
                    TakeStockDisplay.CountedAgo(l.LastCountedAt, data.NowUtc)))
                .ToList(),
            data.NoLocationCount));
    }

    private static async Task<IResult> GetWalkAsync(
        Guid locationId,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var data = await takeStock.GetWalkAsync(locationId, ct);
        if (data.LocationName is null)
        {
            return ApiProblem.Create(
                StatusCodes.Status404NotFound,
                "Location not found",
                "That storage location does not exist.",
                "location_not_found");
        }

        var rows = data.Rows
            .Select(r => new TakeStockWalkRowDto(
                r.ProductId,
                r.ProductName,
                r.RecordedQuantity,
                r.DisplayUnitCode,
                r.DisplayUnitId,
                r.HasActiveStock,
                (r.SupportedUnits ?? [])
                    .Select(u => new TakeStockUnitOptionDto(u.UnitId, u.Code))
                    .ToList(),
                r.CategoryName,
                r.CategorySortOrder))
            .ToList();

        var units = data.Units
            .OrderBy(u => u.Dimension switch
            {
                Dimension.Mass => 0,
                Dimension.Volume => 1,
                Dimension.Count => 2,
                _ => 3,
            })
            .ThenBy(u => u.Code, StringComparer.OrdinalIgnoreCase)
            .Select(u => new TakeStockUnitMetaDto(u.Id.Value, u.Code, u.Name, u.Dimension.ToString()))
            .ToList();

        var groups = data.Groups
            .Select(g => new TakeStockGroupOptionDto(g.Id.Value, g.Name))
            .ToList();

        var categories = data.Categories
            .Select(c => new TakeStockCategoryOptionDto(c.Id.Value, c.Name))
            .ToList();

        var locations = data.Locations
            .Select(l => new TakeStockLocationOptionDto(l.LocationId, l.LocationName))
            .ToList();

        return TypedResults.Ok(new TakeStockWalkResponse(
            data.LocationId,
            data.LocationName,
            data.LastCountedAt,
            data.CountedAgoText,
            rows,
            units,
            groups,
            categories,
            locations));
    }

    private static async Task<IResult> SearchProductsAsync(
        TakeStockService takeStock,
        string? q,
        CancellationToken ct)
    {
        var hits = await takeStock.SearchProductsAsync(q, ct);
        return TypedResults.Ok(new TakeStockProductSearchResponse(
            hits.Select((h, i) => new TakeStockProductSearchHitDto(
                h.ProductId,
                h.Name,
                h.DefaultUnitCode,
                h.DefaultUnitId,
                h.DefaultLocationId,
                h.Score,
                ProductNameMatcher.RankLabel(h.Score, isTopHit: i == 0)))
                .ToList()));
    }

    private static async Task<IResult> ListLotsAsync(
        Guid locationId,
        Guid productId,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var lots = await takeStock.ListLotsAsync(productId, locationId, ct);
        return TypedResults.Ok(new TakeStockLotsResponse(
            productId,
            locationId,
            lots.Select(l => new TakeStockLotDto(
                l.EntryId,
                l.Quantity,
                l.UnitCode,
                l.UnitId,
                l.ExpiryDate,
                l.IsOpen)).ToList()));
    }

    private static async Task<IResult> SaveLotsAsync(
        Guid locationId,
        Guid productId,
        SaveTakeStockLotsRequest request,
        ClaimsPrincipal user,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        if (request.Adjustments is null)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["adjustments"] = ["No adjustments supplied."],
            });
        }

        var result = await takeStock.SaveLotsAsync(
            locationId,
            productId,
            request.Adjustments
                .Select(a => new TakeStockLotAdjustmentInput(
                    a.EntryId, a.Amount, a.UnitId, a.Reason, a.ExpiryDate, a.SetExpiry))
                .ToList(),
            CurrentUserId(user),
            ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", result.Error.Description, "forbidden");
            return ApiProblem.Create(
                StatusCodes.Status422UnprocessableEntity,
                "Lot adjustment failed",
                result.Error.Description,
                "lot_adjustment_failed");
        }

        return TypedResults.Ok(new SaveTakeStockLotsResponse(
            result.Value.Results
                .Select(r => new TakeStockLotAdjustResultDto(r.EntryId, r.IsSuccess, r.Error))
                .ToList(),
            result.Value.CountedAgo));
    }

    private static async Task<IResult> SaveCountsAsync(
        Guid locationId,
        SaveTakeStockCountsRequest request,
        ClaimsPrincipal user,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        if (request.Items is null)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["items"] = ["No items supplied."],
            });
        }

        var result = await takeStock.SaveCountsAsync(
            locationId,
            request.Items
                .Select(i => new TakeStockCountInput(
                    i.ProductId, i.CountedValue, i.CountedUnitId?.ToString(), i.Reason, i.ExpiryDate))
                .ToList(),
            CurrentUserId(user),
            ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", result.Error.Description, "forbidden");
            return ApiProblem.Create(
                StatusCodes.Status500InternalServerError,
                "Save counts failed",
                result.Error.Description,
                "save_counts_failed");
        }

        return TypedResults.Ok(new SaveTakeStockCountsResponse(
            result.Value.Results
                .Select(r => new TakeStockCountResultDto(
                    r.ProductId,
                    r.IsSuccess,
                    r.Error,
                    r.NeedsConversion,
                    r.FromUnitId,
                    r.FromUnitCode,
                    r.ToUnitId,
                    r.ToUnitCode))
                .ToList(),
            result.Value.CountedAgo));
    }

    private static async Task<IResult> CompleteLocationAsync(
        Guid locationId,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var result = await takeStock.CompleteLocationAsync(locationId, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", result.Error.Description, "forbidden");
            return ApiProblem.Create(
                StatusCodes.Status500InternalServerError,
                "Completion failed",
                result.Error.Description,
                "complete_failed");
        }

        return TypedResults.Ok(new CompleteTakeStockResponse(result.Value));
    }

    private static async Task<IResult> AddItemAsync(
        Guid locationId,
        AddTakeStockItemRequest request,
        ClaimsPrincipal user,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var outcome = await takeStock.AddItemAsync(
            locationId,
            new TakeStockAddItemInput(
                request.Name,
                request.DefaultUnitId,
                request.CountedValue,
                request.CountedUnitId,
                request.NewGroupId?.ToString(),
                request.NewGroupName,
                request.CategoryId,
                request.DefaultLocationId,
                request.ExpiryDate,
                request.ConversionFactor),
            CurrentUserId(user),
            ct);

        if (outcome.IsSuccess)
        {
            return TypedResults.Created(
                $"/api/v1/pantry/products/{outcome.ProductId}",
                new AddTakeStockItemResponse(
                    outcome.ProductId!.Value,
                    outcome.ProductName!,
                    outcome.UnitCode!,
                    outcome.UnitId!.Value,
                    outcome.CountedValue));
        }

        if (outcome.NeedsConversion)
        {
            return TypedResults.Problem(
                title: "Unit conversion required",
                detail: outcome.Error ?? "This unit needs a conversion factor before it can be recorded.",
                statusCode: StatusCodes.Status422UnprocessableEntity,
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = "needs_conversion",
                    ["fromUnitId"] = outcome.FromUnitId,
                    ["fromUnitCode"] = outcome.FromUnitCode,
                    ["toUnitId"] = outcome.ToUnitId,
                    ["toUnitCode"] = outcome.ToUnitCode,
                });
        }

        if (outcome.ErrorCode == Error.Unauthorized.Code)
            return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", outcome.Error ?? "Forbidden", "forbidden");

        if (outcome.ErrorCode == "TakeStock.NegativeCount")
            return ApiProblem.Validation(new Dictionary<string, string[]> { ["countedValue"] = [outcome.Error!] });

        if (outcome.ErrorCode is "TakeStock.MissingName" or "TakeStock.MissingUnit" or "TakeStock.UnknownUnit")
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["item"] = [outcome.Error ?? "Invalid item."],
            });
        }

        if (outcome.ErrorCode is "Catalog.DuplicateProductName" or "Product.DuplicateName"
            || (outcome.Error?.Contains("already exists", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Duplicate product name",
                outcome.Error ?? "A product with that name already exists.",
                "duplicate_product_name");
        }

        return ApiProblem.Create(
            StatusCodes.Status422UnprocessableEntity,
            "Could not add item",
            outcome.Error ?? "Failed to create product.",
            "inline_add_failed");
    }

    private static async Task<IResult> AddConversionAsync(
        Guid locationId,
        AddTakeStockConversionRequest request,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var result = await takeStock.AddConversionAsync(
            locationId,
            request.ProductId,
            request.FromUnitId,
            request.ToUnitId,
            request.Factor,
            ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", result.Error.Description, "forbidden");
            if (result.Error.Code is "TakeStock.ConversionInvalidIds" or "TakeStock.ConversionInvalidFactor")
            {
                return ApiProblem.Validation(new Dictionary<string, string[]>
                {
                    ["conversion"] = [result.Error.Description],
                });
            }

            return ApiProblem.Create(
                StatusCodes.Status422UnprocessableEntity,
                "Conversion failed",
                result.Error.Description,
                "conversion_failed");
        }

        return TypedResults.Created(
            $"/api/v1/catalog/products/{request.ProductId}",
            new AddTakeStockConversionResponse(
                request.ProductId,
                request.FromUnitId,
                request.ToUnitId,
                request.Factor));
    }

    private static async Task<IResult> GetNoLocationAsync(
        TakeStockService takeStock,
        CancellationToken ct)
    {
        var data = await takeStock.GetNoLocationAsync(ct);
        return TypedResults.Ok(new TakeStockNoLocationResponse(
            data.Rows
                .Select(r => new TakeStockNoLocationRowDto(
                    r.ProductId,
                    r.ProductName,
                    r.RecordedQuantity,
                    r.DisplayUnitCode,
                    r.DisplayUnitId))
                .ToList(),
            data.Locations
                .Select(l => new TakeStockLocationOptionDto(l.LocationId, l.LocationName))
                .ToList()));
    }

    private static async Task<IResult> SaveNoLocationAsync(
        SaveTakeStockNoLocationRequest request,
        ClaimsPrincipal user,
        TakeStockService takeStock,
        CancellationToken ct)
    {
        if (request.Items is null)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["items"] = ["No items supplied."],
            });
        }

        var result = await takeStock.SaveNoLocationAsync(
            request.Items
                .Select(i => new TakeStockNoLocationSaveInput(
                    i.ProductId, i.LocationId, i.CountedValue, i.CountedUnitId))
                .ToList(),
            CurrentUserId(user),
            ct);

        if (result.IsFailure)
            return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", result.Error.Description, "forbidden");

        return TypedResults.Ok(new SaveTakeStockNoLocationResponse(
            result.Value
                .Select(r => new TakeStockNoLocationResultDto(r.ProductId, r.IsSuccess, r.Error))
                .ToList()));
    }

    private static Guid CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
}

public sealed record TakeStockLocationsResponse(
    IReadOnlyList<TakeStockLocationDto> Locations,
    int NoLocationCount);

public sealed record TakeStockLocationDto(
    Guid LocationId,
    string LocationName,
    DateTimeOffset? LastCountedAt,
    string CountedAgo);

public sealed record TakeStockWalkResponse(
    Guid LocationId,
    string LocationName,
    DateTimeOffset? LastCountedAt,
    string CountedAgo,
    IReadOnlyList<TakeStockWalkRowDto> Rows,
    IReadOnlyList<TakeStockUnitMetaDto> Units,
    IReadOnlyList<TakeStockGroupOptionDto> Groups,
    IReadOnlyList<TakeStockCategoryOptionDto> Categories,
    IReadOnlyList<TakeStockLocationOptionDto> Locations);

public sealed record TakeStockWalkRowDto(
    Guid ProductId,
    string ProductName,
    decimal Recorded,
    string UnitCode,
    Guid UnitId,
    bool HasActiveStock,
    IReadOnlyList<TakeStockUnitOptionDto> SupportedUnits,
    string? CategoryName,
    int CategorySortOrder);

public sealed record TakeStockUnitOptionDto(Guid UnitId, string Code);

public sealed record TakeStockUnitMetaDto(Guid Id, string Code, string Name, string Dimension);

public sealed record TakeStockGroupOptionDto(Guid Id, string Name);

public sealed record TakeStockCategoryOptionDto(Guid Id, string Name);

public sealed record TakeStockLocationOptionDto(Guid Id, string Name);

public sealed record TakeStockProductSearchResponse(IReadOnlyList<TakeStockProductSearchHitDto> Items);

public sealed record TakeStockProductSearchHitDto(
    Guid ProductId,
    string Name,
    string DefaultUnitCode,
    Guid DefaultUnitId,
    Guid? DefaultLocationId,
    double Score,
    string RankLabel);

public sealed record TakeStockLotsResponse(
    Guid ProductId,
    Guid LocationId,
    IReadOnlyList<TakeStockLotDto> Lots);

public sealed record TakeStockLotDto(
    Guid EntryId,
    decimal Quantity,
    string UnitCode,
    Guid UnitId,
    DateOnly? ExpiryDate,
    bool IsOpen);

public sealed record SaveTakeStockLotsRequest(IReadOnlyList<TakeStockLotAdjustmentDto>? Adjustments);

public sealed record TakeStockLotAdjustmentDto(
    Guid? EntryId,
    decimal Amount,
    Guid UnitId,
    string? Reason,
    DateOnly? ExpiryDate,
    bool SetExpiry);

public sealed record SaveTakeStockLotsResponse(
    IReadOnlyList<TakeStockLotAdjustResultDto> Results,
    string? CountedAgo);

public sealed record TakeStockLotAdjustResultDto(
    Guid? EntryId,
    bool IsSuccess,
    string? Error);

public sealed record SaveTakeStockCountsRequest(IReadOnlyList<TakeStockCountItemDto>? Items);

public sealed record TakeStockCountItemDto(
    Guid ProductId,
    decimal CountedValue,
    Guid? CountedUnitId,
    string? Reason,
    DateOnly? ExpiryDate);

public sealed record SaveTakeStockCountsResponse(
    IReadOnlyList<TakeStockCountResultDto> Results,
    string? CountedAgo);

public sealed record TakeStockCountResultDto(
    Guid ProductId,
    bool IsSuccess,
    string? Error,
    bool NeedsConversion,
    Guid? FromUnitId,
    string? FromUnitCode,
    Guid? ToUnitId,
    string? ToUnitCode);

public sealed record CompleteTakeStockResponse(string CountedAgo);

public sealed record AddTakeStockItemRequest(
    string Name,
    Guid DefaultUnitId,
    decimal CountedValue,
    Guid? CountedUnitId,
    Guid? NewGroupId,
    string? NewGroupName,
    Guid? CategoryId,
    Guid? DefaultLocationId,
    DateOnly? ExpiryDate,
    decimal? ConversionFactor);

public sealed record AddTakeStockItemResponse(
    Guid ProductId,
    string ProductName,
    string UnitCode,
    Guid UnitId,
    decimal CountedValue);

public sealed record AddTakeStockConversionRequest(
    Guid ProductId,
    Guid FromUnitId,
    Guid ToUnitId,
    decimal Factor);

public sealed record AddTakeStockConversionResponse(
    Guid ProductId,
    Guid FromUnitId,
    Guid ToUnitId,
    decimal Factor);

public sealed record TakeStockNoLocationResponse(
    IReadOnlyList<TakeStockNoLocationRowDto> Rows,
    IReadOnlyList<TakeStockLocationOptionDto> Locations);

public sealed record TakeStockNoLocationRowDto(
    Guid ProductId,
    string ProductName,
    decimal RecordedQuantity,
    string DisplayUnitCode,
    Guid DisplayUnitId);

public sealed record SaveTakeStockNoLocationRequest(IReadOnlyList<TakeStockNoLocationSaveItemDto>? Items);

public sealed record TakeStockNoLocationSaveItemDto(
    Guid ProductId,
    Guid LocationId,
    decimal CountedValue,
    Guid CountedUnitId);

public sealed record SaveTakeStockNoLocationResponse(IReadOnlyList<TakeStockNoLocationResultDto> Results);

public sealed record TakeStockNoLocationResultDto(
    Guid ProductId,
    bool IsSuccess,
    string? Error);
