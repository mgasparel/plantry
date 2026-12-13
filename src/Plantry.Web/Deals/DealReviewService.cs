using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Pages.Deals;
using Plantry.Web.Pages.Shared;

namespace Plantry.Web.Deals;

public sealed record DealReviewSheetOptions(
    IReadOnlyList<Unit> Units,
    IReadOnlyDictionary<Guid, Unit> UnitById,
    IReadOnlyList<Category> Categories,
    IReadOnlyList<Location> Locations);

public sealed record DealReviewQueueData(
    DealReviewQueueView Queue,
    string DisplayCurrency,
    DealReviewSheetOptions SheetOptions);

public sealed record SingleDealReviewData(
    DealReviewView? Deal,
    string DisplayCurrency,
    DealReviewSheetOptions SheetOptions);

public sealed record DealReviewProductHit(
    Guid ProductId,
    string Name,
    string? RankLabel);

public sealed record CorrectDealInput(
    Guid DealId,
    Guid? ProductId,
    string? NewProductName,
    Guid? NewProductUnitId,
    Guid? NewProductCategoryId,
    Guid? NewProductDefaultLocationId);

public sealed record BulkDealActionOutcome(
    int Succeeded,
    int Failed,
    int EligibleCount,
    string? ToastMessage);

/// <summary>
/// Shared Web-layer Deal Review orchestration service lifted from <c>Pages/Deals/Review.cshtml.cs</c>.
/// Preserves every invariant (server-side SuggestedProductId, duplicate-sibling cleanup, exact-flyer bulk
/// scoping, unit comparability check, and session-scoped Step 1 check/demotion state) across both legacy
/// Razor Pages and <c>/api/v1/deals/review/*</c> Minimal APIs.
/// </summary>
public sealed class DealReviewService(
    ReviewDeals reviewDeals,
    ConfirmDeal confirmDeal,
    RejectDeal rejectDeal,
    DealReviewQueueBuilder queueBuilder,
    DealsReviewFlowSession flowSession,
    ICatalogProductReader catalogProducts,
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    ILocationRepository locations,
    IClock clock,
    ITenantContext tenant,
    DisplayCurrencyAccessor displayCurrency,
    ILogger<DealReviewService> logger)
{
    public async Task<DealReviewSheetOptions> LoadSheetOptionsAsync(CancellationToken ct = default)
    {
        var unitList = await units.ListAsync(ct);
        var unitById = unitList
            .Where(u => u.Id.Value != Guid.Empty)
            .ToDictionary(u => u.Id.Value);

        var activeCategories = (await categories.ListActiveAsync(ct))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var activeLocations = (await locations.ListActiveAsync(ct))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new DealReviewSheetOptions(unitList, unitById, activeCategories, activeLocations);
    }

    public async Task<SingleDealReviewData> GetSingleDealAsync(Guid dealId, CancellationToken ct = default)
    {
        var sheetOptions = await LoadSheetOptionsAsync(ct);
        var currency = await displayCurrency.GetAsync(ct);
        var deal = await reviewDeals.FindAsync(DealId.From(dealId), ct: ct);
        var hydrated = deal is not null ? HydrateUnitDisplay(deal, sheetOptions.UnitById) : null;
        return new SingleDealReviewData(hydrated, currency, sheetOptions);
    }

    public async Task<DealReviewQueueData> GetQueueAsync(
        string? flyer,
        int? step,
        bool autoAdvance,
        CancellationToken ct = default)
    {
        var sheetOptions = await LoadSheetOptionsAsync(ct);
        var currency = await displayCurrency.GetAsync(ct);
        var queue = await queueBuilder.BuildAsync(flyer, step, autoAdvance, ct);
        var hydrated = HydrateUnitDisplays(queue, sheetOptions.UnitById);
        return new DealReviewQueueData(hydrated, currency, sheetOptions);
    }

    public async Task<IReadOnlyList<DealReviewProductHit>> SearchProductsAsync(
        string? q,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q))
            return [];

        var candidates = await catalogProducts.ListCandidatesAsync(ct);
        var hits = ProductNameMatcher.Rank(candidates.Select(c => (c.Id, c.Name)), q.Trim());

        return hits
            .Select((h, i) => new DealReviewProductHit(
                h.Id,
                h.Name,
                ProductNameMatcher.RankLabel(h.Score, isTopHit: i == 0)))
            .ToList();
    }

    public async Task<Result> SetStep1CheckAsync(Guid dealId, bool isChecked, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        if (dealId == Guid.Empty)
            return Error.Custom("Deal.InvalidId", "Deal id is required.");

        await flowSession.SetUncheckedAsync(dealId, isUnchecked: !isChecked, ct);
        return Result.Success();
    }

    public async Task<Result> ConfirmAsync(Guid dealId, Guid userId, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var view = await reviewDeals.FindAsync(DealId.From(dealId), includePurchaseContext: false, ct);
        if (view is null)
            return Error.NotFound;

        if (view.SuggestedProductId is not { } productId)
        {
            logger.LogWarning("Confirm rejected for deal {DealId}: no suggested product to accept.", dealId);
            return Error.Custom("Deal.Confirm.NoSuggestion", "This deal has no suggested product to confirm.");
        }

        var result = await confirmDeal.ConfirmAsync(DealId.From(dealId), productId, userId, ct);
        if (result.IsFailure)
        {
            logger.LogWarning("Confirm deal {DealId} failed: {ErrorCode}.", dealId, result.Error.Code);
            return result.Error;
        }

        await RejectDuplicateSiblingsAsync(view, userId, ct);
        return Result.Success();
    }

    public async Task<Result> CorrectAsync(CorrectDealInput input, Guid userId, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var view = await reviewDeals.FindAsync(DealId.From(input.DealId), includePurchaseContext: false, ct);
        if (view is null)
        {
            logger.LogWarning("Correct deal {DealId} rejected: target was not found.", input.DealId);
            return Error.NotFound;
        }

        if (view.Status == DealStatus.Rejected)
        {
            logger.LogWarning("Correct deal {DealId} rejected: target is already rejected.", input.DealId);
            return Error.Custom("Deal.AlreadyRejected", "Rejected deals cannot be corrected.");
        }

        var resolved = await ResolveCorrectionProductAsync(input, ct);
        if (resolved.IsFailure)
            return resolved.Error;

        var result = await confirmDeal.CorrectAsync(DealId.From(input.DealId), resolved.Value, userId, ct);
        if (result.IsFailure)
        {
            logger.LogWarning("Correct deal {DealId} failed: {ErrorCode}.", input.DealId, result.Error.Code);
            return result.Error;
        }

        await RejectDuplicateSiblingsAsync(view, userId, ct);
        return Result.Success();
    }

    public async Task<Result> RejectAsync(
        Guid dealId,
        Guid userId,
        bool rememberNegative = false,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var view = await reviewDeals.FindAsync(DealId.From(dealId), includePurchaseContext: false, ct);
        var result = await rejectDeal.RejectAsync(DealId.From(dealId), userId, rememberNegative, ct);
        if (result.IsSuccess && view is not null)
        {
            await RejectDuplicateSiblingsAsync(view, userId, ct);
        }
        else if (result.IsFailure)
        {
            logger.LogWarning("Reject deal {DealId} failed: {ErrorCode}.", dealId, result.Error.Code);
        }

        return result;
    }

    public async Task<Result<BulkDealActionOutcome>> ConfirmAllAsync(
        string? flyer,
        Guid[]? dealIds,
        bool checklistCommit,
        Guid userId,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var eligible = await EligibleActiveFlyerDealsAsync(
            flyer,
            d => ReviewStepClassifier.IsConfirmableHigh(d),
            ct);

        IReadOnlyList<DealReviewView> toConfirm;
        IReadOnlyList<DealReviewView> toDemote = [];
        if (checklistCommit)
        {
            var checkedSet = (dealIds ?? []).ToHashSet();
            toConfirm = eligible.Where(d => checkedSet.Contains(d.DealId.Value)).ToList();
            toDemote = eligible.Where(d => !checkedSet.Contains(d.DealId.Value)).ToList();
        }
        else
        {
            toConfirm = ScopeToRequestedIds(eligible, dealIds, verb: "ConfirmAll");
        }

        var confirmed = 0;
        var failed = 0;
        foreach (var deal in toConfirm)
        {
            try
            {
                var productId = deal.SuggestedProductId!.Value;
                var result = await confirmDeal.ConfirmAsync(deal.DealId, productId, userId, ct);
                if (result.IsSuccess)
                {
                    confirmed++;
                    await RejectDuplicateSiblingsAsync(deal, userId, ct);
                }
                else
                {
                    failed++;
                    logger.LogWarning("ConfirmAll: deal {DealId} failed: {ErrorCode}.", deal.DealId.Value, result.Error.Code);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "ConfirmAll: exception confirming deal {DealId}.", deal.DealId.Value);
            }
        }

        if (checklistCommit)
        {
            await flowSession.CommitAsync(
                demote: toDemote.Select(d => d.DealId.Value),
                clearUnchecked: eligible.Select(d => d.DealId.Value),
                ct);
        }

        var toast = toConfirm.Count > 0 ? ConfirmOutcomeToast(confirmed, failed) : null;
        return new BulkDealActionOutcome(confirmed, failed, toConfirm.Count, toast);
    }

    public async Task<Result<BulkDealActionOutcome>> DismissAllAsync(
        string? flyer,
        Guid[]? dealIds,
        Guid userId,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var eligible = await EligibleActiveFlyerDealsAsync(
            flyer,
            d => d.Confidence == MatchConfidence.None,
            ct);
        eligible = ScopeToRequestedIds(eligible, dealIds, verb: "DismissAll");

        var dismissed = 0;
        var failed = 0;
        foreach (var deal in eligible)
        {
            try
            {
                var result = await rejectDeal.RejectAsync(deal.DealId, userId, ct: ct);
                if (result.IsSuccess)
                {
                    dismissed++;
                    await RejectDuplicateSiblingsAsync(deal, userId, ct);
                }
                else
                {
                    failed++;
                    logger.LogWarning("DismissAll: deal {DealId} failed: {ErrorCode}.", deal.DealId.Value, result.Error.Code);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "DismissAll: exception rejecting deal {DealId}.", deal.DealId.Value);
            }
        }

        var toast = eligible.Count > 0 ? DismissOutcomeToast(dismissed, failed) : null;
        return new BulkDealActionOutcome(dismissed, failed, eligible.Count, toast);
    }

    private async Task<Result<Guid>> ResolveCorrectionProductAsync(CorrectDealInput input, CancellationToken ct)
    {
        if (input.ProductId is { } existing && existing != Guid.Empty)
            return existing;

        if (!string.IsNullOrWhiteSpace(input.NewProductName)
            && input.NewProductUnitId is { } unitId
            && unitId != Guid.Empty)
        {
            var command = new CreateProductCommand(
                input.NewProductName.Trim(),
                unitId,
                input.NewProductCategoryId is { } c && c != Guid.Empty ? c : null,
                input.NewProductDefaultLocationId is { } l && l != Guid.Empty ? l : null,
                products,
                units,
                categories,
                locations,
                clock,
                tenant);

            var created = await command.ExecuteAsync(ct);
            if (created.IsFailure)
            {
                logger.LogWarning(
                    "Inline product create failed while correcting deal {DealId}: {ErrorCode}.",
                    input.DealId, created.Error.Code);
                return created.Error;
            }

            return created.Value.Value;
        }

        logger.LogWarning("Correct deal {DealId} rejected: neither an existing nor a new product was supplied.", input.DealId);
        return Error.Custom("Deal.Correct.NoProduct", "Neither an existing nor a new product was supplied.");
    }

    private async Task<IReadOnlyList<DealReviewView>> EligibleActiveFlyerDealsAsync(
        string? flyer,
        Func<DealReviewView, bool> predicate,
        CancellationToken ct)
    {
        var projection = await reviewDeals.ProjectPendingQueueAsync(ct);
        var activeFlyer = flyer is null
            ? null
            : projection.Flyers.FirstOrDefault(f => f.Key == flyer);
        return activeFlyer is null
            ? []
            : activeFlyer.Deals.Where(predicate).ToList();
    }

    private async Task RejectDuplicateSiblingsAsync(DealReviewView view, Guid userId, CancellationToken ct)
    {
        foreach (var siblingId in view.DuplicateDealIds ?? [])
        {
            try
            {
                var result = await rejectDeal.RejectAsync(DealId.From(siblingId), userId, ct: ct);
                if (result.IsFailure)
                    logger.LogWarning("Duplicate sibling cleanup failed for deal {DealId}: {ErrorCode}.", siblingId, result.Error.Code);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Duplicate sibling cleanup failed for deal {DealId}.", siblingId);
            }
        }
    }

    private IReadOnlyList<DealReviewView> ScopeToRequestedIds(
        IReadOnlyList<DealReviewView> eligible,
        Guid[]? dealIds,
        string verb)
    {
        if (dealIds is null || dealIds.Length == 0)
            return eligible;

        var requested = dealIds.ToHashSet();
        var scoped = eligible.Where(d => requested.Contains(d.DealId.Value)).ToList();

        var ignored = requested.Where(id => scoped.All(d => d.DealId.Value != id)).ToList();
        if (ignored.Count > 0)
            logger.LogInformation(
                "{Verb}: ignored {Count} requested id(s) outside the eligible set: {Ids}.",
                verb, ignored.Count, string.Join(", ", ignored));

        return scoped;
    }

    public static DealReviewQueueView HydrateUnitDisplays(
        DealReviewQueueView queue,
        IReadOnlyDictionary<Guid, Unit> unitById)
    {
        var hydratedDeals = queue.Deals.Select(d => HydrateUnitDisplay(d, unitById)).ToList();
        var hydratedById = hydratedDeals.ToDictionary(d => d.DealId.Value);

        IReadOnlyList<DealReviewView> Hydrate(IReadOnlyList<DealReviewView> deals) =>
            deals.Select(d => hydratedById.TryGetValue(d.DealId.Value, out var hydrated) ? hydrated : d).ToList();

        return queue with
        {
            Deals = hydratedDeals,
            Step1Deals = Hydrate(queue.Step1Deals),
            Step2Deals = Hydrate(queue.Step2Deals),
            Step3Deals = Hydrate(queue.Step3Deals),
            ActiveFlyer = queue.ActiveFlyer is { } flyer
                ? flyer with { Deals = Hydrate(flyer.Deals) }
                : null,
        };
    }

    public static DealReviewView HydrateUnitDisplay(
        DealReviewView deal,
        IReadOnlyDictionary<Guid, Unit> unitById) => deal with
    {
        DealUnitCode = deal.UnitId is { } dealUnitId
                       && unitById.TryGetValue(dealUnitId, out var dealUnit)
            ? dealUnit.Code
            : null,
        SuggestedProductUnitCode = deal.SuggestedProductUnitId is { } productUnitId
                                   && unitById.TryGetValue(productUnitId, out var productUnit)
            ? productUnit.Code
            : null,
        SuggestedProductUnitFactorToBase = deal.SuggestedProductUnitId is { } factorUnitId
                                           && unitById.TryGetValue(factorUnitId, out var factorUnit)
            ? factorUnit.FactorToBase
            : null,
        Purchase = HydratePurchaseContext(deal, unitById),
    };

    private static DealPurchaseContext? HydratePurchaseContext(
        DealReviewView deal,
        IReadOnlyDictionary<Guid, Unit> unitById)
    {
        if (deal.Purchase is not { } purchase)
            return null;

        var dealUnit = deal.UnitId is { } dealUnitId
            && unitById.TryGetValue(dealUnitId, out var resolvedDealUnit)
            ? resolvedDealUnit
            : null;
        var productUnit = deal.SuggestedProductUnitId is { } productUnitId
            && unitById.TryGetValue(productUnitId, out var resolvedProductUnit)
            ? resolvedProductUnit
            : null;

        var comparable = dealUnit is not null && productUnit is not null
            && (dealUnit.Id == productUnit.Id
                || (dealUnit.Dimension == productUnit.Dimension
                    && dealUnit.Dimension is Dimension.Mass or Dimension.Volume));

        return comparable
            ? purchase
            : purchase with { DealUnitPrice = null, PercentDelta = null };
    }

    public static string ConfirmOutcomeToast(int confirmed, int failed)
    {
        if (failed == 0)
            return $"Confirmed {confirmed} {(confirmed == 1 ? "match" : "matches")}";
        if (confirmed == 0)
            return $"Couldn't confirm — {failed} failed. Try again.";
        return $"Confirmed {confirmed}, {failed} failed";
    }

    public static string DismissOutcomeToast(int dismissed, int failed)
    {
        if (failed == 0)
            return $"Dismissed {dismissed} {(dismissed == 1 ? "deal" : "deals")}";
        if (dismissed == 0)
            return $"Couldn't dismiss — {failed} failed. Try again.";
        return $"Dismissed {dismissed}, {failed} failed";
    }
}
