using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Pages.Pantry.Products;
using Plantry.Web.Pages.Shared;
using Plantry.Web.Pantry;

namespace Plantry.Web.Api;

internal static class PantryEndpoints
{
    public static RouteGroupBuilder MapPantryEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/pantry")
            .WithTags("Pantry")
            .RequireAuthorization();

        // ── Pantry Index & Add Stock ──────────────────────────────────────────
        group.MapGet("/products", ListPantryAsync)
            .WithName("GetPantryProducts")
            .Produces<PantryListResponse>(StatusCodes.Status200OK);

        group.MapGet("/add-stock-options", GetAddStockOptionsAsync)
            .WithName("GetPantryAddStockOptions")
            .Produces<PantryAddStockOptionsResponse>(StatusCodes.Status200OK);

        group.MapPost("/stock", AddStockAsync)
            .WithName("PostPantryStock")
            .Produces<PantryStockAddedResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // ── Product Detail & Mutations ────────────────────────────────────────
        group.MapGet("/products/{id:guid}", GetProductDetailAsync)
            .WithName("GetPantryProductDetail")
            .Produces<PantryProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/stock", AddProductStockAsync)
            .WithName("PostPantryProductStock")
            .Produces<PantryProductDetailResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/products/{id:guid}/consume", ConsumeProductStockAsync)
            .WithName("PostPantryProductConsume")
            .Produces<PantryConsumeResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/products/{id:guid}/lots/{entryId:guid}/discard", DiscardLotAsync)
            .WithName("PostPantryLotDiscard")
            .Produces<PantryConsumeResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/lots/{entryId:guid}/open", MarkLotOpenedAsync)
            .WithName("PostPantryLotOpen")
            .Produces<PantryLotActionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/products/{id:guid}/lots/{entryId:guid}/open", UnmarkLotOpenedAsync)
            .WithName("DeletePantryLotOpen")
            .Produces<PantryLotActionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/products/{id:guid}/lots/{entryId:guid}/move-preview", GetMovePreviewAsync)
            .WithName("GetPantryLotMovePreview")
            .Produces<PantryMovePreviewResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/lots/{entryId:guid}/move", MoveLotAsync)
            .WithName("PostPantryLotMove")
            .Produces<PantryProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/products/{id:guid}/threshold", PutThresholdAsync)
            .WithName("PutPantryProductThreshold")
            .Produces<PantryProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/price", PostPriceAsync)
            .WithName("PostPantryProductPrice")
            .Produces<PantryProductDetailResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/products/{id:guid}/lots/{entryId:guid}/amend-preview", GetAmendPreviewAsync)
            .WithName("GetPantryLotAmendPreview")
            .Produces<PantryAmendPreviewResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/products/{id:guid}/lots/{entryId:guid}/amend", PostAmendPurchaseAsync)
            .WithName("PostPantryLotAmend")
            .Produces<PantryLotActionResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return group;
    }

    // ── Pantry Index ──────────────────────────────────────────────────────────

    private static async Task<IResult> ListPantryAsync(
        [FromQuery] string? scope,
        [FromQuery] string? q,
        [FromQuery] string? expiry,
        [FromQuery] string? category,
        [FromQuery] string? location,
        [FromQuery] bool? hideVariants,
        [FromQuery] bool? produced,
        [FromQuery] string? sort,
        [FromQuery] bool? desc,
        PantryListQuery listQuery,
        CancellationToken ct)
    {
        var result = await listQuery.ListAsync(
            new PantryListFilter(
                scope, q, expiry, category, location,
                hideVariants ?? false, produced ?? false, sort, desc ?? false),
            ct);

        var items = result.Items.Select(item =>
        {
            string? expiryLabel = null;
            string? expiryTier = null;
            if (item.SoonestExpiry is { } exp && item.ExpiryTone is ExpiryTone.Expired or ExpiryTone.Soon)
            {
                (expiryLabel, expiryTier) = ExpiryDisplay.Format(exp, result.TodayUtc);
            }

            return new PantryListItemDto(
                item.ProductId,
                item.Name,
                item.CategoryName,
                item.LocationDisplay,
                item.IsVariant,
                item.IsParent,
                item.IsArchived,
                item.IsProduced,
                item.IsStocked,
                item.TotalQuantity,
                item.DisplayUnitCode,
                item.LotCount,
                item.SoonestExpiry?.ToString("yyyy-MM-dd"),
                item.ExpiryTone.ToString(),
                expiryLabel,
                expiryTier);
        }).ToList();

        return TypedResults.Ok(new PantryListResponse(
            result.Scope,
            result.TodayUtc.ToString("yyyy-MM-dd"),
            items,
            result.Categories,
            result.Locations));
    }

    private static async Task<IResult> GetAddStockOptionsAsync(
        PantryListQuery listQuery,
        CancellationToken ct)
    {
        var (products, units, locations) = await listQuery.GetAddStockOptionsAsync(ct);
        return TypedResults.Ok(new PantryAddStockOptionsResponse(
            products.Select(p => new PantryStockableProductDto(p.Id, p.Name, p.DefaultUnitId, p.DefaultLocationId)).ToList(),
            units.Select(u => new PantryUnitOptionDto(u.Id.Value, u.Code, u.Name, u.Dimension.ToString())).ToList(),
            locations.Select(l => new PantryLocationOptionDto(l.Id.Value, l.Name, l.IsFrozen)).ToList()));
    }

    private static async Task<IResult> AddStockAsync(
        [FromBody] AddPantryStockRequest request,
        HttpContext http,
        PantryListQuery listQuery,
        CancellationToken ct)
    {
        var errors = ValidateAddStock(request.ProductId, request.Quantity, request.UnitId, request.LocationId, request.ExpiryDate, out var parsedExpiry);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await listQuery.AddStockAsync(
            request.ProductId, request.Quantity, request.UnitId, request.LocationId,
            parsedExpiry, ResolveUserId(http), ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        return TypedResults.Created(
            $"/api/v1/pantry/products/{request.ProductId}",
            new PantryStockAddedResponse(result.Value.Value));
    }

    // ── Product Detail & Actions ──────────────────────────────────────────────

    private static async Task<IResult> GetProductDetailAsync(
        Guid id,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var data = await service.GetDetailAsync(id, ct);
        return data is null
            ? ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found")
            : TypedResults.Ok(ToDetailResponse(data));
    }

    private static async Task<IResult> AddProductStockAsync(
        Guid id,
        [FromBody] AddProductStockRequest request,
        HttpContext http,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var errors = ValidateAddStock(id, request.Quantity, request.UnitId, request.LocationId, request.ExpiryDate, out var parsedExpiry);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await service.AddStockAsync(
            id, request.Quantity, request.UnitId, request.LocationId, parsedExpiry, ResolveUserId(http), ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        return refreshed is null
            ? ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found")
            : TypedResults.Created($"/api/v1/pantry/products/{id}", ToDetailResponse(refreshed));
    }

    private static async Task<IResult> ConsumeProductStockAsync(
        Guid id,
        [FromBody] ConsumePantryStockRequest request,
        HttpContext http,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Amount <= 0)
            errors["amount"] = ["Amount must be greater than zero."];
        if (request.UnitId == Guid.Empty)
            errors["unitId"] = ["Choose a unit."];
        if (!Enum.TryParse<StockReason>(request.Reason, ignoreCase: true, out var reason)
            || reason is not (StockReason.Consumed or StockReason.Discarded or StockReason.Correction))
        {
            errors["reason"] = ["Reason must be Consumed, Discarded, or Correction."];
        }
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await service.ConsumeAsync(
            id, request.Amount, request.UnitId, reason, request.TargetEntryId, ResolveUserId(http), ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var notice = PantryProductDetailService.BuildConsumeNotice(result.Value);
        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(new PantryConsumeResponse(
            ToDetailResponse(refreshed),
            notice,
            result.Value.ShortfallAmount));
    }

    private static async Task<IResult> DiscardLotAsync(
        Guid id,
        Guid entryId,
        HttpContext http,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var result = await service.DiscardLotAsync(id, entryId, ResolveUserId(http), ct);
        if (result is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Lot not found.", "lot_not_found");
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(new PantryConsumeResponse(
            ToDetailResponse(refreshed),
            Notice: null,
            result.Value.ShortfallAmount));
    }

    private static async Task<IResult> MarkLotOpenedAsync(
        Guid id,
        Guid entryId,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var result = await service.MarkOpenedAsync(id, entryId, ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(new PantryLotActionResponse(
            ToDetailResponse(refreshed),
            PantryProductDetailService.FormatMarkOpenedToast(result.Value)));
    }

    private static async Task<IResult> UnmarkLotOpenedAsync(
        Guid id,
        Guid entryId,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var result = await service.UnmarkOpenedAsync(id, entryId, ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(new PantryLotActionResponse(
            ToDetailResponse(refreshed),
            PantryProductDetailService.FormatUnmarkedToast(result.Value)));
    }

    private static async Task<IResult> GetMovePreviewAsync(
        Guid id,
        Guid entryId,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var preview = await service.GetMovePreviewAsync(id, entryId, ct);
        if (preview is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Lot not found.", "lot_not_found");

        return TypedResults.Ok(new PantryMovePreviewResponse(
            preview.EntryId,
            preview.ProductName,
            preview.LotQuantity,
            preview.UnitCode,
            preview.SourceLocationName,
            preview.SourceIsFrozen,
            preview.ExistingExpiryDisplay,
            preview.TransitionFactDisplay,
            preview.ThawedAtDisplay,
            new PantryMoveExpiryPreviewDto(preview.FreezePreview.Kind.ToString(), preview.FreezePreview.CandidateDisplay, preview.FreezePreview.Note),
            new PantryMoveExpiryPreviewDto(preview.ThawPreview.Kind.ToString(), preview.ThawPreview.CandidateDisplay, preview.ThawPreview.Note),
            preview.Destinations.Select(d => new PantryMoveDestinationDto(d.Id, d.Name, d.IsFrozen, d.IsCurrent)).ToList(),
            preview.DefaultDestinationId));
    }

    private static async Task<IResult> MoveLotAsync(
        Guid id,
        Guid entryId,
        [FromBody] MovePantryLotRequest request,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.LocationId == Guid.Empty)
            errors["locationId"] = ["Choose a destination."];
        if (request.Quantity <= 0)
            errors["quantity"] = ["Quantity must be greater than zero."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await service.MoveLotAsync(id, entryId, request.LocationId, request.Quantity, ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(ToDetailResponse(refreshed));
    }

    private static async Task<IResult> PutThresholdAsync(
        Guid id,
        [FromBody] SetPantryThresholdRequest request,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        if (request.Threshold is < 0)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["threshold"] = ["Threshold must be zero or greater."],
            });
        }

        var normalized = request.Threshold is > 0 ? request.Threshold : null;
        var result = await service.SetThresholdAsync(id, normalized, ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(ToDetailResponse(refreshed));
    }

    private static async Task<IResult> PostPriceAsync(
        Guid id,
        [FromBody] SetPantryPriceRequest request,
        HttpContext http,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Price < 0.01m)
            errors["price"] = ["Price must be at least 0.01."];
        if (request.Quantity <= 0)
            errors["quantity"] = ["Quantity must be greater than zero."];
        if (request.UnitId == Guid.Empty)
            errors["unitId"] = ["Choose a unit."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await service.SetPriceAsync(id, request.Price, request.Quantity, request.UnitId, ResolveUserId(http), ct);
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(ToDetailResponse(refreshed));
    }

    private static async Task<IResult> GetAmendPreviewAsync(
        Guid id,
        Guid entryId,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        var sheet = await service.GetAmendPreviewAsync(id, entryId, ct);
        if (sheet is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Amendable purchase line not found.", "not_found");

        return TypedResults.Ok(new PantryAmendPreviewResponse(
            sheet.EntryId,
            sheet.Blocked,
            sheet.BlockedMessage,
            sheet.MerchantText,
            sheet.ReceiptDateDisplay,
            sheet.ReceiptLineText,
            sheet.Price,
            sheet.EnteredQuantity,
            sheet.PreviouslyFixedQuantity,
            sheet.ConsumedTotal,
            sheet.UnitCode,
            sheet.CurrencySymbol));
    }

    private static async Task<IResult> PostAmendPurchaseAsync(
        Guid id,
        Guid entryId,
        [FromBody] AmendPantryPurchaseRequest request,
        HttpContext http,
        PantryProductDetailService service,
        CancellationToken ct)
    {
        if (request.Quantity <= 0)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["quantity"] = ["Quantity must be greater than zero."],
            });
        }

        var result = await service.AmendPurchaseAsync(id, entryId, request.Quantity, ResolveUserId(http), ct);
        if (result is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Amendable purchase line not found.", "not_found");
        if (result.IsFailure)
            return MapPantryError(result.Error);

        var refreshed = await service.GetDetailAsync(id, ct);
        if (refreshed is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", "Product not found.", "not_found");

        return TypedResults.Ok(new PantryLotActionResponse(ToDetailResponse(refreshed), result.Value));
    }

    // ── Helpers & Error Mapping ───────────────────────────────────────────────

    private static Dictionary<string, string[]> ValidateAddStock(
        Guid productId, decimal quantity, Guid unitId, Guid locationId, string? expiryDate, out DateOnly? parsedExpiry)
    {
        parsedExpiry = null;
        var errors = new Dictionary<string, string[]>();
        if (productId == Guid.Empty)
            errors["productId"] = ["Choose a product."];
        if (quantity <= 0)
            errors["quantity"] = ["Quantity must be greater than zero."];
        if (unitId == Guid.Empty)
            errors["unitId"] = ["Choose a unit."];
        if (locationId == Guid.Empty)
            errors["locationId"] = ["Choose a location."];
        if (!string.IsNullOrWhiteSpace(expiryDate))
        {
            if (DateOnly.TryParse(expiryDate, out var parsed))
                parsedExpiry = parsed;
            else
                errors["expiryDate"] = ["Expiry date must be YYYY-MM-DD."];
        }
        return errors;
    }

    private static Guid ResolveUserId(HttpContext http) =>
        Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : Guid.Empty;

    private static PantryProductDetailResponse ToDetailResponse(PantryProductDetailData data)
    {
        var d = data.Detail;

        var datedLots = d.Lots.Where(l => l.ExpiryDate.HasValue).OrderBy(l => l.ExpiryDate).ToList();
        PantryNextExpiryDto? nextExpiry = null;
        if (datedLots.Count > 0)
        {
            var soonest = datedLots[0];
            var exp = soonest.ExpiryDate!.Value;
            var tone = InventoryQueryService.ToneFor(exp, data.TodayLocal, data.ExpiringSoonDays);
            string? label = null;
            string? tier = null;
            if (tone is ExpiryTone.Expired or ExpiryTone.Soon)
                (label, tier) = ExpiryDisplay.Format(exp, data.TodayLocal);

            nextExpiry = new PantryNextExpiryDto(
                exp.ToString("yyyy-MM-dd"),
                exp.ToString("d MMM"),
                soonest.LocationName,
                tone.ToString(),
                label,
                tier);
        }

        var lots = d.Lots.Select(l =>
        {
            var tone = InventoryQueryService.ToneFor(l.ExpiryDate, data.TodayLocal, data.ExpiringSoonDays);
            string? label = null;
            string? tier = null;
            if (l.ExpiryDate is { } exp && tone is ExpiryTone.Expired or ExpiryTone.Soon)
                (label, tier) = ExpiryDisplay.Format(exp, data.TodayLocal);

            return new PantryStockLotDto(
                l.EntryId.Value,
                l.Quantity,
                l.UnitId,
                l.UnitCode,
                l.ExpiryDate?.ToString("yyyy-MM-dd"),
                l.ExpiryDate?.ToString("d MMM"),
                tone.ToString(),
                label,
                tier,
                l.LocationId,
                l.LocationName,
                l.PurchasedAt?.ToString("d MMM"),
                l.IsOpen,
                l.FrozenAt,
                l.ThawedAt);
        }).ToList();

        var variants = d.Variants.Select(v => new PantryVariantStockDto(
            v.VariantId, v.Name, v.OnHand, v.UnitCode, v.ConvertedOnHand, v.IsLow)).ToList();

        var history = d.History.Select(h =>
        {
            PantryProvenanceChipDto? chipDto = data.Chips.TryGetValue(h.JournalId, out var chip)
                ? new PantryProvenanceChipDto(chip.Kind.ToString(), chip.Label, chip.TargetId, chip.LineAnchorId)
                : null;
            Guid? amendLineId = h.Reason == StockReason.Purchase && data.AmendableLines.TryGetValue(h.StockEntryId, out var lineId)
                ? lineId
                : null;

            return new PantryHistoryRowDto(
                h.JournalId,
                h.StockEntryId,
                h.Delta,
                h.UnitCode,
                h.Reason.ToString(),
                h.SourceType?.ToString(),
                h.OccurredAt,
                data.HistoryWhenLocal.GetValueOrDefault(h.JournalId, ""),
                chipDto,
                amendLineId.HasValue,
                amendLineId);
        }).ToList();

        PantryStatsDto? statsDto = data.Stats is { } s
            ? new PantryStatsDto(
                s.PriceHistory.Select(p => new PantryPricePointDto(p.ObservedAt.ToString("yyyy-MM-dd"), p.UnitPrice)).ToList(),
                PriceSparkline.BuildPoints(s.PriceHistory),
                s.DisplayMedianUnitPrice,
                s.DisplayMedianUnitCode,
                s.Currency,
                s.DisplayMedianUnitPrice is { } med && !string.IsNullOrEmpty(s.Currency)
                    ? MoneyDisplay.Format(med, s.Currency)
                    : null,
                s.DaysOfSupply,
                s.WasteRate)
            : null;

        var recipes = data.RecipeUsages
            .Select(r => new PantryRecipeUsageDto(r.RecipeId, r.Name, r.IsConsumer, r.IsProducer))
            .ToList();

        return new PantryProductDetailResponse(
            d.ProductId,
            d.Name,
            d.CategoryName,
            d.DisplayUnitCode,
            data.CatalogProduct?.DefaultUnitId ?? Guid.Empty,
            data.IsParentProduct,
            d.TotalQuantity,
            d.LowStockThreshold,
            d.IsRunningLow,
            data.TodayLocal.ToString("yyyy-MM-dd"),
            data.ExpiringSoonDays,
            nextExpiry,
            new PantryPriceDisplayDto(
                data.PriceDisplayText != "No price recorded yet",
                data.PriceDisplayText,
                CanEdit: !data.IsParentProduct,
                DisabledReason: data.IsParentProduct ? PantryProductDetailService.ParentPriceHint : null),
            statsDto,
            lots,
            variants,
            d.UnconvertedVariantIds.ToList(),
            history,
            recipes);
    }

    private static IResult MapPantryError(Error error)
    {
        if (error == Error.NotFound)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Not found", error.Description, "not_found");
        if (error == Error.Unauthorized)
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, "Unauthorized", error.Description, "unauthorized");

        return error.Code switch
        {
            "Catalog.UnresolvableConversion" => ApiProblem.Create(
                StatusCodes.Status422UnprocessableEntity, "Unit conversion needed", error.Description, "needs_conversion"),
            "Inventory.ProductCannotHoldStock" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Product cannot hold stock", error.Description, "product_cannot_hold_stock"),
            "Inventory.ParentCannotRecordPrice" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Parent product cannot record price", error.Description, "parent_cannot_record_price"),
            "Inventory.AmendmentClosedByCorrection" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Amendment window closed", error.Description, "amendment_closed"),
            "Inventory.AmendBelowConsumed" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Quantity below consumed total", error.Description, "amend_below_consumed"),
            "Inventory.LotNotActive" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Lot is depleted", error.Description, "lot_not_active"),
            "Inventory.LotAlreadyOpen" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Lot already open", error.Description, "lot_already_open"),
            "Inventory.LotNotOpen" => ApiProblem.Create(
                StatusCodes.Status409Conflict, "Lot not open", error.Description, "lot_not_open"),
            "Inventory.UnknownProduct" or "Inventory.UnknownLocation" or "Inventory.LotNotFound" or "Inventory.NoStock" => ApiProblem.Create(
                StatusCodes.Status404NotFound, "Not found", error.Description, error.Code.Replace('.', '_').ToLowerInvariant()),
            _ => ApiProblem.Create(
                StatusCodes.Status400BadRequest, "Invalid request", error.Description, error.Code.Replace('.', '_').ToLowerInvariant()),
        };
    }
}

public sealed record PantryListResponse(
    string Scope,
    string Today,
    IReadOnlyList<PantryListItemDto> Items,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Locations);

public sealed record PantryListItemDto(
    Guid ProductId,
    string Name,
    string? CategoryName,
    string? LocationDisplay,
    bool IsVariant,
    bool IsParent,
    bool IsArchived,
    bool IsProduced,
    bool IsStocked,
    decimal TotalQuantity,
    string DisplayUnitCode,
    int LotCount,
    string? SoonestExpiry,
    string ExpiryTone,
    string? ExpiryLabel,
    string? ExpiryTier);

public sealed record PantryAddStockOptionsResponse(
    IReadOnlyList<PantryStockableProductDto> Products,
    IReadOnlyList<PantryUnitOptionDto> Units,
    IReadOnlyList<PantryLocationOptionDto> Locations);

public sealed record PantryStockableProductDto(
    Guid Id,
    string Name,
    Guid DefaultUnitId,
    Guid? DefaultLocationId);

public sealed record PantryUnitOptionDto(Guid Id, string Code, string Name, string Dimension);

public sealed record PantryLocationOptionDto(Guid Id, string Name, bool IsFrozen);

public sealed record AddPantryStockRequest(
    Guid ProductId,
    decimal Quantity,
    Guid UnitId,
    Guid LocationId,
    string? ExpiryDate);

public sealed record AddProductStockRequest(
    decimal Quantity,
    Guid UnitId,
    Guid LocationId,
    string? ExpiryDate);

public sealed record PantryStockAddedResponse(Guid EntryId);

public sealed record ConsumePantryStockRequest(
    decimal Amount,
    Guid UnitId,
    string Reason,
    Guid? TargetEntryId);

public sealed record PantryConsumeResponse(
    PantryProductDetailResponse Detail,
    string? Notice,
    decimal ShortfallAmount);

public sealed record PantryLotActionResponse(
    PantryProductDetailResponse Detail,
    string Toast);

public sealed record PantryMovePreviewResponse(
    Guid EntryId,
    string ProductName,
    decimal LotQuantity,
    string UnitCode,
    string SourceLocationName,
    bool SourceIsFrozen,
    string ExistingExpiryDisplay,
    string? TransitionFactDisplay,
    string? ThawedAtDisplay,
    PantryMoveExpiryPreviewDto FreezePreview,
    PantryMoveExpiryPreviewDto ThawPreview,
    IReadOnlyList<PantryMoveDestinationDto> Destinations,
    Guid DefaultDestinationId);

public sealed record PantryMoveExpiryPreviewDto(string Kind, string? CandidateDisplay, string Note);

public sealed record PantryMoveDestinationDto(Guid Id, string Name, bool IsFrozen, bool IsCurrent);

public sealed record MovePantryLotRequest(Guid LocationId, decimal Quantity);

public sealed record SetPantryThresholdRequest(decimal? Threshold);

public sealed record SetPantryPriceRequest(decimal Price, decimal Quantity, Guid UnitId);

public sealed record PantryAmendPreviewResponse(
    Guid EntryId,
    bool Blocked,
    string? BlockedMessage,
    string? MerchantText,
    string ReceiptDateDisplay,
    string ReceiptLineText,
    decimal? Price,
    decimal EnteredQuantity,
    decimal? PreviouslyFixedQuantity,
    decimal ConsumedTotal,
    string UnitCode,
    string CurrencySymbol);

public sealed record AmendPantryPurchaseRequest(decimal Quantity);

public sealed record PantryProductDetailResponse(
    Guid ProductId,
    string Name,
    string? CategoryName,
    string DisplayUnitCode,
    Guid DefaultUnitId,
    bool IsParentProduct,
    decimal TotalQuantity,
    decimal? LowStockThreshold,
    bool IsRunningLow,
    string Today,
    int ExpiringSoonDays,
    PantryNextExpiryDto? NextExpiry,
    PantryPriceDisplayDto Price,
    PantryStatsDto? Stats,
    IReadOnlyList<PantryStockLotDto> Lots,
    IReadOnlyList<PantryVariantStockDto> Variants,
    IReadOnlyList<Guid> UnconvertedVariantIds,
    IReadOnlyList<PantryHistoryRowDto> History,
    IReadOnlyList<PantryRecipeUsageDto> Recipes);

public sealed record PantryNextExpiryDto(
    string ExpiryDate,
    string ShortDate,
    string? LocationName,
    string Tone,
    string? Label,
    string? Tier);

public sealed record PantryPriceDisplayDto(
    bool HasPrice,
    string DisplayText,
    bool CanEdit,
    string? DisabledReason);

public sealed record PantryPricePointDto(string ObservedOn, decimal UnitPrice);

public sealed record PantryStatsDto(
    IReadOnlyList<PantryPricePointDto> PriceHistory,
    string SparklinePoints,
    decimal? MedianUnitPrice,
    string? MedianUnitCode,
    string Currency,
    string? MedianFormatted,
    decimal? DaysOfSupply,
    decimal? WasteRate);

public sealed record PantryStockLotDto(
    Guid EntryId,
    decimal Quantity,
    Guid UnitId,
    string UnitCode,
    string? ExpiryDate,
    string? ShortExpiryDate,
    string ExpiryTone,
    string? ExpiryLabel,
    string? ExpiryTier,
    Guid LocationId,
    string? LocationName,
    string? PurchasedShortDate,
    bool IsOpen,
    DateTimeOffset? FrozenAt,
    DateTimeOffset? ThawedAt);

public sealed record PantryVariantStockDto(
    Guid VariantId,
    string Name,
    decimal OnHand,
    string UnitCode,
    decimal? ConvertedOnHand,
    bool IsLow);

public sealed record PantryProvenanceChipDto(
    string Kind,
    string Label,
    Guid TargetId,
    Guid? LineAnchorId);

public sealed record PantryHistoryRowDto(
    Guid JournalId,
    Guid StockEntryId,
    decimal Delta,
    string UnitCode,
    string Reason,
    string? SourceType,
    DateTimeOffset OccurredAt,
    string WhenLocal,
    PantryProvenanceChipDto? Provenance,
    bool CanAmend,
    Guid? AmendImportLineId);

public sealed record PantryRecipeUsageDto(
    Guid RecipeId,
    string Name,
    bool IsConsumer,
    bool IsProducer);
