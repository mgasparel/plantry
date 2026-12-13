using System.Security.Claims;
using Plantry.Market.Application;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Deals;
using Plantry.Web.Pages.Deals;

namespace Plantry.Web.Api;

internal static class DealsEndpoints
{
    public static RouteGroupBuilder MapDealsEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/deals")
            .WithTags("Deals")
            .RequireAuthorization();

        group.MapGet("/", GetDealsBoardAsync)
            .WithName("GetDealsBoard")
            .Produces<DealsBoardResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/{dealId:guid}/add-to-shopping", AddDealToShoppingAsync)
            .WithName("AddDealToShopping")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/review", GetDealReviewAsync)
            .WithName("GetDealReview")
            .Produces<DealReviewResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/review/products/search", SearchDealReviewProductsAsync)
            .WithName("SearchDealReviewProducts")
            .Produces<DealReviewProductSearchResponse>(StatusCodes.Status200OK);

        group.MapPut("/review/step1-check", SetDealReviewStep1CheckAsync)
            .WithName("SetDealReviewStep1Check")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/review/{dealId:guid}/confirm", ConfirmDealAsync)
            .WithName("ConfirmDeal")
            .Produces<DealReviewMutationResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/review/{dealId:guid}/correct", CorrectDealAsync)
            .WithName("CorrectDeal")
            .Produces<DealReviewMutationResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/review/{dealId:guid}/reject", RejectDealAsync)
            .WithName("RejectDeal")
            .Produces<DealReviewMutationResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/review/confirm-all", ConfirmAllDealsAsync)
            .WithName("ConfirmAllDeals")
            .Produces<DealReviewBulkMutationResponse>(StatusCodes.Status200OK);

        group.MapPost("/review/dismiss-all", DismissAllDealsAsync)
            .WithName("DismissAllDeals")
            .Produces<DealReviewBulkMutationResponse>(StatusCodes.Status200OK);

        return group;
    }

    private static async Task<IResult> GetDealsBoardAsync(
        DealsBoardService dealsBoard,
        CancellationToken ct)
    {
        var data = await dealsBoard.GetBoardAsync(ct);

        ActiveDealDto MapActive(DealView d) => new(
            d.DealId.Value,
            d.StoreId,
            d.StoreName,
            d.ProductId,
            d.ProductName,
            d.DisplayName,
            d.CategoryName,
            d.CategoryLabel,
            d.RawName,
            d.Brand,
            d.SaleStory,
            d.Price,
            MoneyDisplay.Format(d.Price, data.DisplayCurrency),
            d.Quantity,
            d.ValidFrom,
            d.ValidTo,
            d.AutoMatched);

        var alerts = data.Alerts
            .Select(a => new StockUpAlertDto(
                a.ProductId,
                a.ProductName,
                a.DealId.Value,
                a.StoreId,
                a.StoreName,
                a.Price,
                MoneyDisplay.Format(a.Price, data.DisplayCurrency),
                a.ValidFrom,
                a.ValidTo,
                a.PurchaseCount))
            .ToList();

        return TypedResults.Ok(new DealsBoardResponse(
            data.DisplayCurrency,
            data.Board.IsEmpty,
            data.Board.PendingCount,
            alerts,
            data.Board.Active.Select(MapActive).ToList(),
            data.GroupedByStore.Select(g => new DealGroupDto(g.Label, g.Deals.Select(MapActive).ToList())).ToList(),
            data.GroupedByCategory.Select(g => new DealGroupDto(g.Label, g.Deals.Select(MapActive).ToList())).ToList()));
    }

    private static async Task<IResult> AddDealToShoppingAsync(
        Guid dealId,
        AddDealToShoppingRequest request,
        DealsBoardService dealsBoard,
        CancellationToken ct)
    {
        var ok = await dealsBoard.AddAlertToShoppingAsync(request.ProductId, dealId, ct);
        if (!ok)
        {
            return ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["productId"] = ["Valid productId and dealId are required."],
            });
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetDealReviewAsync(
        DealReviewService reviewService,
        string? flyer,
        int? step,
        Guid? dealId,
        CancellationToken ct)
    {
        if (dealId is { } singleId)
        {
            var single = await reviewService.GetSingleDealAsync(singleId, ct);
            if (single.Deal is null)
            {
                return ApiProblem.Create(
                    StatusCodes.Status404NotFound,
                    "Deal not found",
                    "That deal was not found or has already been rejected.",
                    "deal_not_found");
            }

            return TypedResults.Ok(MapSingleResponse(single));
        }

        var data = await reviewService.GetQueueAsync(flyer, step, autoAdvance: false, ct);
        return TypedResults.Ok(MapQueueResponse(data));
    }

    private static async Task<IResult> SearchDealReviewProductsAsync(
        DealReviewService reviewService,
        string? q,
        CancellationToken ct)
    {
        var hits = await reviewService.SearchProductsAsync(q, ct);
        return TypedResults.Ok(new DealReviewProductSearchResponse(
            hits.Select(h => new DealReviewProductHitDto(h.ProductId, h.Name, h.RankLabel)).ToList()));
    }

    private static async Task<IResult> SetDealReviewStep1CheckAsync(
        SetStep1CheckRequest request,
        DealReviewService reviewService,
        CancellationToken ct)
    {
        var result = await reviewService.SetStep1CheckAsync(request.DealId, request.IsChecked, ct);
        if (result.IsFailure)
            return MapDealError(result.Error);

        return TypedResults.NoContent();
    }

    private static async Task<IResult> ConfirmDealAsync(
        Guid dealId,
        DealReviewActionContextRequest? request,
        ClaimsPrincipal user,
        DealReviewService reviewService,
        CancellationToken ct)
    {
        var result = await reviewService.ConfirmAsync(dealId, CurrentUserId(user), ct);
        if (result.IsFailure)
            return MapDealError(result.Error);

        var queue = await reviewService.GetQueueAsync(request?.Flyer, request?.Step, autoAdvance: true, ct);
        return TypedResults.Ok(new DealReviewMutationResponse(MapQueueResponse(queue), null));
    }

    private static async Task<IResult> CorrectDealAsync(
        Guid dealId,
        CorrectDealApiRequest request,
        ClaimsPrincipal user,
        DealReviewService reviewService,
        CancellationToken ct)
    {
        var result = await reviewService.CorrectAsync(
            new CorrectDealInput(
                dealId,
                request.ProductId,
                request.NewProductName,
                request.NewProductUnitId,
                request.NewProductCategoryId,
                request.NewProductDefaultLocationId),
            CurrentUserId(user),
            ct);

        if (result.IsFailure)
            return MapDealError(result.Error);

        var queue = await reviewService.GetQueueAsync(request.Flyer, request.Step, autoAdvance: true, ct);
        return TypedResults.Ok(new DealReviewMutationResponse(MapQueueResponse(queue), "Match saved"));
    }

    private static async Task<IResult> RejectDealAsync(
        Guid dealId,
        RejectDealApiRequest? request,
        ClaimsPrincipal user,
        DealReviewService reviewService,
        CancellationToken ct)
    {
        var result = await reviewService.RejectAsync(
            dealId,
            CurrentUserId(user),
            request?.RememberNegative ?? false,
            ct);

        if (result.IsFailure)
            return MapDealError(result.Error);

        var queue = await reviewService.GetQueueAsync(request?.Flyer, request?.Step, autoAdvance: true, ct);
        return TypedResults.Ok(new DealReviewMutationResponse(MapQueueResponse(queue), null));
    }

    private static async Task<IResult> ConfirmAllDealsAsync(
        ConfirmAllDealsApiRequest request,
        ClaimsPrincipal user,
        DealReviewService reviewService,
        CancellationToken ct)
    {
        var outcome = await reviewService.ConfirmAllAsync(
            request.Flyer,
            request.DealIds,
            request.ChecklistCommit ?? false,
            CurrentUserId(user),
            ct);

        if (outcome.IsFailure)
            return MapDealError(outcome.Error);

        var queue = await reviewService.GetQueueAsync(request.Flyer, request.Step, autoAdvance: true, ct);
        return TypedResults.Ok(new DealReviewBulkMutationResponse(
            MapQueueResponse(queue),
            outcome.Value.Succeeded,
            outcome.Value.Failed,
            outcome.Value.EligibleCount,
            outcome.Value.ToastMessage));
    }

    private static async Task<IResult> DismissAllDealsAsync(
        DismissAllDealsApiRequest request,
        ClaimsPrincipal user,
        DealReviewService reviewService,
        CancellationToken ct)
    {
        var outcome = await reviewService.DismissAllAsync(
            request.Flyer,
            request.DealIds,
            CurrentUserId(user),
            ct);

        if (outcome.IsFailure)
            return MapDealError(outcome.Error);

        var queue = await reviewService.GetQueueAsync(request.Flyer, request.Step, autoAdvance: true, ct);
        return TypedResults.Ok(new DealReviewBulkMutationResponse(
            MapQueueResponse(queue),
            outcome.Value.Succeeded,
            outcome.Value.Failed,
            outcome.Value.EligibleCount,
            outcome.Value.ToastMessage));
    }

    private static DealReviewResponse MapSingleResponse(SingleDealReviewData data)
    {
        var (units, categories, locations) = MapSheetOptions(data.SheetOptions);
        return new DealReviewResponse(
            data.DisplayCurrency,
            IsSingleCorrection: true,
            SingleDeal: MapItem(data.Deal!, data.DisplayCurrency),
            Rail: new FlyerRailDto(false, FlyerRail.CompactThreshold, 0, 0, 0, "today", []),
            ActiveFlyerKey: null,
            ActiveFlyerStoreName: null,
            ActiveFlyerPendingCount: 0,
            ActiveFlyerExpiresInDays: 0,
            ShowHandoff: false,
            ReviewedCount: 0,
            TotalCount: 0,
            OverallPercent: 0,
            ActiveStep: 1,
            Step1Deals: [],
            Step2Deals: [],
            Step3Deals: [],
            UncheckedIds: [],
            UnitOptions: units,
            CategoryOptions: categories,
            LocationOptions: locations);
    }

    private static DealReviewResponse MapQueueResponse(DealReviewQueueData data)
    {
        var q = data.Queue;
        var overallPercent = q.TotalCount == 0 ? 0 : (int)Math.Round(q.ReviewedCount * 100.0 / q.TotalCount);
        var (units, categories, locations) = MapSheetOptions(data.SheetOptions);

        var rail = new FlyerRailDto(
            q.Rail.IsCompact,
            FlyerRail.CompactThreshold,
            q.Rail.WaitingCount,
            q.Rail.WaitingDeals,
            q.Rail.SoonestExpiryDays,
            q.Rail.SoonestExpiryLabel,
            q.Rail.Chapters.Select(c => new FlyerRailChapterDto(
                c.Key,
                c.StoreName,
                c.ValidFrom,
                c.ValidTo,
                c.ValidRange,
                c.ExpiresInDays,
                c.PendingCount,
                c.IsActive,
                c.IsDone,
                c.IsUrgent,
                c.PendingExpiryLabel,
                c.ExpiryShort,
                c.FlyerUrl)).ToList());

        return new DealReviewResponse(
            data.DisplayCurrency,
            IsSingleCorrection: false,
            SingleDeal: null,
            Rail: rail,
            ActiveFlyerKey: q.ActiveFlyerKey,
            ActiveFlyerStoreName: q.ActiveFlyer?.StoreName,
            ActiveFlyerPendingCount: q.ActiveFlyer?.PendingCount ?? 0,
            ActiveFlyerExpiresInDays: q.ActiveFlyer?.ExpiresInDays ?? 0,
            ShowHandoff: q.ShowHandoff,
            ReviewedCount: q.ReviewedCount,
            TotalCount: q.TotalCount,
            OverallPercent: overallPercent,
            ActiveStep: (int)q.ActiveStep,
            Step1Deals: q.Step1Deals.Select(d => MapItem(d, data.DisplayCurrency)).ToList(),
            Step2Deals: q.Step2Deals.Select(d => MapItem(d, data.DisplayCurrency)).ToList(),
            Step3Deals: q.Step3Deals.Select(d => MapItem(d, data.DisplayCurrency)).ToList(),
            UncheckedIds: q.UncheckedIds.ToList(),
            UnitOptions: units,
            CategoryOptions: categories,
            LocationOptions: locations);
    }

    private static DealReviewItemDto MapItem(DealReviewView d, string currency)
    {
        DealPurchaseContextDto? purchaseDto = null;
        if (d.Purchase is { } p)
        {
            var avgForDisplay = DealReviewDisplay.AverageUnitPriceForDisplay(p, d.SuggestedProductUnitFactorToBase);
            var basis = string.IsNullOrWhiteSpace(d.SuggestedProductUnitCode)
                ? string.Empty
                : $" / {d.SuggestedProductUnitCode}";
            var comparisonNote = p.PercentDelta is null ? DealReviewDisplay.BuildPriceComparisonNote(d) : null;
            var intervalLabel = p.AveragePurchaseInterval is { } interval
                ? DealReviewDisplay.FormatPurchaseInterval(interval)
                : null;

            purchaseDto = new DealPurchaseContextDto(
                avgForDisplay,
                MoneyDisplay.Format(avgForDisplay, currency),
                basis,
                p.PercentDelta,
                comparisonNote,
                intervalLabel,
                p.LastPurchasedAt);
        }

        return new DealReviewItemDto(
            d.DealId.Value,
            d.StoreId,
            d.StoreName,
            d.RawName,
            DealReviewDisplay.TitleCase(d.RawName),
            d.Brand,
            d.SaleStory,
            d.Price,
            MoneyDisplay.Format(d.Price, currency),
            d.Quantity,
            d.DealUnitCode,
            DealReviewDisplay.FormatPriceBasis(d.Quantity, d.DealUnitCode),
            d.ValidFrom,
            d.ValidTo,
            d.Confidence.ToString(),
            d.Reasoning,
            d.Status.ToString(),
            d.AutoMatched,
            d.IsAlreadyConfirmed,
            DealReviewDisplay.IsNoise(d.Price),
            d.HasSuggestion,
            d.SuggestedProductId,
            d.SuggestedProductName,
            d.SuggestedProductIsParent,
            d.SuggestedProductUnitCode,
            d.HasKnownUnitMismatch,
            DealReviewDisplay.BuildUnitMismatchHint(d),
            purchaseDto);
    }

    private static (
        IReadOnlyList<DealReviewUnitOptionDto> Units,
        IReadOnlyList<DealReviewSelectOptionDto> Categories,
        IReadOnlyList<DealReviewSelectOptionDto> Locations)
        MapSheetOptions(DealReviewSheetOptions options)
    {
        var units = options.Units
            .OrderBy(u => u.Dimension switch
            {
                Dimension.Mass => 0,
                Dimension.Volume => 1,
                Dimension.Count => 2,
                _ => 3,
            })
            .ThenBy(u => u.Code, StringComparer.OrdinalIgnoreCase)
            .Select(u => new DealReviewUnitOptionDto(u.Id.Value, u.Code, u.Name, u.Dimension.ToString()))
            .ToList();

        var categories = options.Categories
            .Select(c => new DealReviewSelectOptionDto(c.Id.Value, c.Name))
            .ToList();

        var locations = options.Locations
            .Select(l => new DealReviewSelectOptionDto(l.Id.Value, l.Name))
            .ToList();

        return (units, categories, locations);
    }

    private static Guid CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static IResult MapDealError(Error error)
    {
        if (error == Error.Unauthorized)
            return ApiProblem.Create(StatusCodes.Status403Forbidden, "Forbidden", error.Description, "forbidden");

        if (error == Error.NotFound)
            return ApiProblem.Create(StatusCodes.Status404NotFound, "Deal not found", error.Description, "not_found");

        return error.Code switch
        {
            "Deal.Confirm.NoSuggestion" => ApiProblem.Create(StatusCodes.Status422UnprocessableEntity, "No suggestion to confirm", error.Description, "no_suggestion"),
            "Deals.ConfirmDeal.ParentHasNoVariants" => ApiProblem.Create(StatusCodes.Status422UnprocessableEntity, "Parent has no variants", error.Description, "parent_has_no_variants"),
            "Deals.ConfirmDeal.UnknownProduct" => ApiProblem.Create(StatusCodes.Status422UnprocessableEntity, "Unknown product", error.Description, "unknown_product"),
            "Deal.AlreadyRejected" => ApiProblem.Create(StatusCodes.Status409Conflict, "Deal already rejected", error.Description, "already_rejected"),
            "Catalog.DuplicateProductName" or "Product.DuplicateName" => ApiProblem.Create(StatusCodes.Status409Conflict, "Duplicate product name", error.Description, "duplicate_product_name"),
            "Deals.ConfirmDeal.CommitFailed" or "Deals.RejectDeal.CommitFailed" => ApiProblem.Create(StatusCodes.Status500InternalServerError, "Commit failed", error.Description, "commit_failed"),
            _ => ApiProblem.Validation(new Dictionary<string, string[]>
            {
                ["deal"] = [error.Description],
            }),
        };
    }
}

public sealed record DealsBoardResponse(
    string DisplayCurrency,
    bool IsEmpty,
    int PendingCount,
    IReadOnlyList<StockUpAlertDto> Alerts,
    IReadOnlyList<ActiveDealDto> ActiveDeals,
    IReadOnlyList<DealGroupDto> GroupedByStore,
    IReadOnlyList<DealGroupDto> GroupedByCategory);

public sealed record StockUpAlertDto(
    Guid ProductId,
    string ProductName,
    Guid DealId,
    Guid StoreId,
    string StoreName,
    decimal Price,
    string FormattedPrice,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    int PurchaseCount);

public sealed record ActiveDealDto(
    Guid DealId,
    Guid StoreId,
    string StoreName,
    Guid? ProductId,
    string? ProductName,
    string DisplayName,
    string? CategoryName,
    string CategoryLabel,
    string RawName,
    string? Brand,
    string? SaleStory,
    decimal Price,
    string FormattedPrice,
    decimal? Quantity,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    bool AutoMatched);

public sealed record DealGroupDto(string Label, IReadOnlyList<ActiveDealDto> Deals);

public sealed record AddDealToShoppingRequest(Guid ProductId);

public sealed record DealReviewResponse(
    string DisplayCurrency,
    bool IsSingleCorrection,
    DealReviewItemDto? SingleDeal,
    FlyerRailDto Rail,
    string? ActiveFlyerKey,
    string? ActiveFlyerStoreName,
    int ActiveFlyerPendingCount,
    int ActiveFlyerExpiresInDays,
    bool ShowHandoff,
    int ReviewedCount,
    int TotalCount,
    int OverallPercent,
    int ActiveStep,
    IReadOnlyList<DealReviewItemDto> Step1Deals,
    IReadOnlyList<DealReviewItemDto> Step2Deals,
    IReadOnlyList<DealReviewItemDto> Step3Deals,
    IReadOnlyList<Guid> UncheckedIds,
    IReadOnlyList<DealReviewUnitOptionDto> UnitOptions,
    IReadOnlyList<DealReviewSelectOptionDto> CategoryOptions,
    IReadOnlyList<DealReviewSelectOptionDto> LocationOptions);

public sealed record FlyerRailDto(
    bool IsCompact,
    int CompactThreshold,
    int WaitingCount,
    int WaitingDeals,
    int SoonestExpiryDays,
    string SoonestExpiryLabel,
    IReadOnlyList<FlyerRailChapterDto> Chapters);

public sealed record FlyerRailChapterDto(
    string Key,
    string StoreName,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    string ValidRange,
    int ExpiresInDays,
    int PendingCount,
    bool IsActive,
    bool IsDone,
    bool IsUrgent,
    string PendingExpiryLabel,
    string ExpiryShort,
    string? FlyerUrl);

public sealed record DealReviewItemDto(
    Guid DealId,
    Guid StoreId,
    string StoreName,
    string RawName,
    string DisplayName,
    string? Brand,
    string? SaleStory,
    decimal Price,
    string FormattedPrice,
    decimal? Quantity,
    string? DealUnitCode,
    string? PriceBasis,
    DateOnly ValidFrom,
    DateOnly ValidTo,
    string Confidence,
    string? Reasoning,
    string Status,
    bool AutoMatched,
    bool IsAlreadyConfirmed,
    bool IsNoise,
    bool HasSuggestion,
    Guid? SuggestedProductId,
    string? SuggestedProductName,
    bool SuggestedProductIsParent,
    string? SuggestedProductUnitCode,
    bool HasKnownUnitMismatch,
    string? UnitMismatchHint,
    DealPurchaseContextDto? Purchase);

public sealed record DealPurchaseContextDto(
    decimal AverageUnitPrice,
    string FormattedAverageUnitPrice,
    string AveragePriceBasis,
    decimal? PercentDelta,
    string? PriceComparisonNote,
    string? AveragePurchaseIntervalLabel,
    DateOnly LastPurchasedAt);

public sealed record DealReviewUnitOptionDto(Guid Id, string Code, string Name, string Dimension);

public sealed record DealReviewSelectOptionDto(Guid Id, string Name);

public sealed record DealReviewProductSearchResponse(IReadOnlyList<DealReviewProductHitDto> Items);

public sealed record DealReviewProductHitDto(Guid ProductId, string Name, string? RankLabel);

public sealed record SetStep1CheckRequest(Guid DealId, bool IsChecked);

public sealed record DealReviewActionContextRequest(string? Flyer, int? Step);

public sealed record CorrectDealApiRequest(
    Guid? ProductId,
    string? NewProductName,
    Guid? NewProductUnitId,
    Guid? NewProductCategoryId,
    Guid? NewProductDefaultLocationId,
    string? Flyer,
    int? Step);

public sealed record RejectDealApiRequest(string? Flyer, int? Step, bool? RememberNegative);

public sealed record ConfirmAllDealsApiRequest(
    string? Flyer,
    int? Step,
    Guid[]? DealIds,
    bool? ChecklistCommit);

public sealed record DismissAllDealsApiRequest(
    string? Flyer,
    int? Step,
    Guid[]? DealIds);

public sealed record DealReviewMutationResponse(DealReviewResponse Queue, string? Toast);

public sealed record DealReviewBulkMutationResponse(
    DealReviewResponse Queue,
    int Succeeded,
    int Failed,
    int EligibleCount,
    string? Toast);
