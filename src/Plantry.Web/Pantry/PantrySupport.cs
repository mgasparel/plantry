using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Market.Application;
using Plantry.Market.Domain;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Pages.Pantry.Products;
using Plantry.Web.Pages.Shared;

namespace Plantry.Web.Pantry;

public sealed record PantryListFilter(
    string? Scope,
    string? Query,
    string? Expiry,
    string? Category,
    string? Location,
    bool HideVariants,
    bool Produced,
    string? Sort,
    bool Descending);

public sealed record PantryListResult(
    string Scope,
    DateOnly TodayUtc,
    IReadOnlyList<PantryListItem> Items,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Locations);

/// <summary>
/// Lifted Pantry list/filter/sort/add-stock orchestration shared by <c>Pages/Pantry/Index.cshtml.cs</c>
/// and <c>/api/v1/pantry</c> (ADR-025 Slice 3).
/// </summary>
public sealed class PantryListQuery(
    InventoryQueryService queries,
    ICatalogReadFacade catalog,
    IProductStockRepository stocks,
    IUnitRepository units,
    ICategoryRepository categories,
    ILocationRepository locations,
    ProductQueryService catalogProducts,
    IClock clock,
    ITenantContext tenant,
    ILogger<AddStockCommand> addStockLogger)
{
    public const string ScopeInStock = "instock";
    public const string ScopeEverything = "everything";

    public static string NormalizeScope(string? scope) =>
        string.Equals(scope, ScopeEverything, StringComparison.OrdinalIgnoreCase)
            ? ScopeEverything
            : ScopeInStock;

    public async Task<PantryListResult> ListAsync(PantryListFilter filter, CancellationToken ct = default)
    {
        var scope = NormalizeScope(filter.Scope);
        var loaded = await LoadItemsAsync(scope == ScopeEverything, ct);
        var filtered = Filter(loaded, filter.Query, filter.Expiry, filter.Category, filter.Location, filter.HideVariants, filter.Produced);
        var sorted = ApplySort(filtered, filter.Sort, filter.Descending).ToList();

        var categoryNames = (await categories.ListActiveAsync(ct))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => c.Name)
            .ToList();
        var locationNames = (await locations.ListActiveAsync(ct))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => l.Name)
            .ToList();

        return new PantryListResult(
            scope,
            DateOnly.FromDateTime(clock.UtcNow.UtcDateTime),
            sorted,
            categoryNames,
            locationNames);
    }

    public async Task<IReadOnlyList<PantryListItem>> LoadItemsAsync(bool everything, CancellationToken ct = default)
    {
        var items = await queries.ListPantryAsync(ct);
        if (!everything) return items;

        var everythingCatalog = await catalogProducts.ListEverythingAsync(ct);
        return MergeEverythingScope(items, everythingCatalog);
    }

    public async Task<Result<StockEntryId>> AddStockAsync(
        Guid productId,
        decimal quantity,
        Guid unitId,
        Guid locationId,
        DateOnly? expiryDate,
        Guid userId,
        CancellationToken ct = default)
    {
        var expiry = expiryDate ?? await catalogProducts.DefaultExpiryDateAsync(productId, ct);
        var todayUtc = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

        var cmd = new AddStockCommand(
            productId,
            quantity,
            unitId,
            locationId,
            userId,
            skuId: null,
            expiryDate: expiry,
            purchasedAt: todayUtc,
            stocks,
            catalog,
            clock,
            tenant,
            logger: addStockLogger);

        return await cmd.ExecuteAsync(ct);
    }

    public async Task<(IReadOnlyList<CatalogProductInfo> Products, IReadOnlyList<Unit> Units, IReadOnlyList<Location> Locations)>
        GetAddStockOptionsAsync(CancellationToken ct = default)
    {
        var stockableProducts = (await catalog.ListProductsAsync(ct))
            .Where(p => p.CanHoldStock)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var orderedUnits = UnitQueries.OrderForDropdown(await units.ListAsync(ct)).ToList();
        var activeLocations = (await locations.ListActiveAsync(ct))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (stockableProducts, orderedUnits, activeLocations);
    }

    public static IReadOnlyList<PantryListItem> MergeEverythingScope(
        IReadOnlyList<PantryListItem> inStock,
        IReadOnlyList<ProductListItem> everythingCatalog)
    {
        var stockedIds = inStock.Select(i => i.ProductId).ToHashSet();
        var unstocked = everythingCatalog
            .Where(p => !stockedIds.Contains(p.Id.Value))
            .Select(p => new PantryListItem(
                ProductId: p.Id.Value,
                Name: p.Name,
                CategoryName: p.CategoryName,
                LocationDisplay: null,
                IsVariant: p.IsVariant,
                TotalQuantity: 0m,
                DisplayUnitCode: p.DefaultUnitCode,
                LotCount: 0,
                SoonestExpiry: null,
                ExpiryTone: ExpiryTone.None,
                IsStocked: false,
                IsParent: p.IsParent,
                IsArchived: p.IsArchived,
                IsProduced: p.IsProduced));

        return [.. inStock, .. unstocked];
    }

    public static IReadOnlyList<PantryListItem> Filter(
        IReadOnlyList<PantryListItem> items,
        string? q,
        string? expiry,
        string? category,
        string? location,
        bool hideVariants,
        bool produced)
    {
        IEnumerable<PantryListItem> rows = items;
        if (produced)
            rows = rows.Where(i => i.IsProduced);
        if (!string.IsNullOrWhiteSpace(q))
            rows = rows.Where(i => i.Name.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase));
        rows = expiry switch
        {
            "soon" => rows.Where(i => i.ExpiryTone is ExpiryTone.Soon),
            "expired" => rows.Where(i => i.ExpiryTone is ExpiryTone.Expired),
            _ => rows,
        };
        if (!string.IsNullOrWhiteSpace(category))
            rows = rows.Where(i => i.CategoryName == category);
        if (!string.IsNullOrWhiteSpace(location))
            rows = rows.Where(i => i.LocationDisplay == location);
        if (hideVariants)
            rows = rows.Where(i => !i.IsVariant);
        return rows.ToList();
    }

    private static readonly Dictionary<string, Func<PantryListItem, IComparable?>> SortKeys = new()
    {
        ["name"] = i => i.Name,
        ["category"] = i => i.CategoryName,
        ["location"] = i => i.LocationDisplay,
        ["kind"] = i => i.IsVariant,
        ["expiry"] = i => i.SoonestExpiry,
    };

    public static IEnumerable<PantryListItem> ApplySort(
        IEnumerable<PantryListItem> rows,
        string? sortKey,
        bool descending)
    {
        if (string.IsNullOrWhiteSpace(sortKey)) return rows;

        if (sortKey == "qty")
        {
            var stocked = rows.Where(i => i.IsStocked);
            var sortedStocked = descending
                ? stocked.OrderByDescending(i => i.TotalQuantity)
                : stocked.OrderBy(i => i.TotalQuantity);
            var unstocked = rows.Where(i => !i.IsStocked).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase);
            return sortedStocked.Concat(unstocked);
        }

        return SortKeys.TryGetValue(sortKey, out var key)
            ? (descending ? rows.OrderByDescending(key) : rows.OrderBy(key))
            : rows;
    }
}

public sealed record PantryProductDetailData(
    ProductStockDetail Detail,
    CatalogProductInfo? CatalogProduct,
    bool IsParentProduct,
    string PriceDisplayText,
    StatsPanelViewModel? Stats,
    IReadOnlyList<RecipeProductUsage> RecipeUsages,
    IReadOnlyDictionary<Guid, ProvenanceChip> Chips,
    IReadOnlyDictionary<Guid, Guid> AmendableLines,
    IReadOnlyDictionary<Guid, string> HistoryWhenLocal,
    DateOnly TodayLocal,
    int ExpiringSoonDays);

/// <summary>
/// Lifted product stock detail &amp; mutation orchestration shared by <c>Pages/Pantry/Products/Detail.cshtml.cs</c>
/// and <c>/api/v1/pantry/products/{id}/*</c> (ADR-025 Slice 3).
/// </summary>
public sealed class PantryProductDetailService(
    InventoryQueryService queries,
    IProductStockRepository stocks,
    ILowStockRuleRepository rules,
    IProductConversionProvider conversions,
    IProductRepository productRepository,
    ICatalogReadFacade catalog,
    IUnitRepository units,
    ILocationRepository locations,
    IStockProvenanceReader provenance,
    IAmendableLineReader amendableLineReader,
    IExpiringSoonHorizon expiringSoonHorizon,
    IPriceObservationRepository priceRepository,
    IUnitPriceCalculator priceCalculator,
    PricingQueries pricingQueries,
    ProductQueryService catalogProducts,
    RecipesUsingProductQuery recipeUsages,
    DisplayCurrencyAccessor displayCurrency,
    IImportSessionRepository sessions,
    IAmendStockPort amendStock,
    IAmendPricePort amendPrice,
    IClock clock,
    ITenantContext tenant,
    ILogger<ConsumeStockCommand> consumeLogger,
    ILogger<SetLowStockThresholdCommand> thresholdLogger,
    ILogger<AddStockCommand> addStockLogger,
    ILogger<RecordObservationCommand> priceLogger,
    ILogger<MarkStockOpenedCommand> markOpenedLogger,
    ILogger<UnmarkStockOpenedCommand> unmarkOpenedLogger,
    ILogger<TransferStockCommand> transferLogger,
    ILogger<AmendCommittedLineCommand> amendLogger)
{
    public const int MinPricePointsForSparkline = 2;
    public const string ParentPriceHint = "Prices can only be set on variants, not on parent products.";

    public async Task<PantryProductDetailData?> GetDetailAsync(Guid productId, CancellationToken ct = default)
    {
        var detail = await queries.FindDetailAsync(productId, ct);
        if (detail is null) return null;

        var catalogProduct = await catalog.FindProductAsync(productId, ct);
        var isParent = catalogProduct is not null && !catalogProduct.CanHoldStock;
        var parentRollup = isParent ? await BuildParentPriceRollupAsync(productId, ct) : null;

        var (chips, amendableLines) = await LoadChipsAndAmendableAsync(detail, ct);
        var priceDisplay = await BuildPriceDisplayAsync(productId, catalogProduct, parentRollup, ct);
        var stats = await BuildStatsAsync(productId, catalogProduct, parentRollup, ct);
        var recipes = await recipeUsages.ExecuteAsync(productId, ct);
        var horizon = await expiringSoonHorizon.GetDaysAsync(ct);

        var nowLocal = clock.ToLocal(clock.UtcNow);
        var todayLocal = DateOnly.FromDateTime(nowLocal.DateTime);
        var historyWhenLocal = detail.History.ToDictionary(
            r => r.JournalId,
            r => FormatRelativeWhen(clock.ToLocal(r.OccurredAt), nowLocal));

        return new PantryProductDetailData(
            detail,
            catalogProduct,
            isParent,
            priceDisplay,
            stats,
            recipes,
            chips,
            amendableLines,
            historyWhenLocal,
            todayLocal,
            horizon);
    }

    public async Task<MoveSheetViewModel?> GetMovePreviewAsync(Guid productId, Guid entryId, CancellationToken ct = default)
    {
        var detail = await queries.FindDetailAsync(productId, ct);
        if (detail is null) return null;
        return await BuildMoveSheetAsync(detail, productId, entryId, ct);
    }

    public async Task<MoveSheetViewModel?> BuildMoveSheetAsync(
        ProductStockDetail detail,
        Guid productId,
        Guid entryId,
        CancellationToken ct = default)
    {
        var lot = detail.Lots.FirstOrDefault(l => l.EntryId == StockEntryId.From(entryId));
        if (lot is null) return null;

        var product = await catalog.FindProductAsync(productId, ct);
        var allLocations = await locations.ListActiveAsync(ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

        var sourceIsFrozen = allLocations.FirstOrDefault(l => l.Id == LocationId.From(lot.LocationId))?.IsFrozen ?? false;

        var destinations = allLocations
            .Select(l => new MoveDestinationOption(l.Id.Value, l.Name, l.IsFrozen, l.Id.Value == lot.LocationId))
            .ToList();

        var defaultDestinationId = destinations.FirstOrDefault(d => !d.IsCurrent && d.IsFrozen != sourceIsFrozen)?.Id
            ?? destinations.FirstOrDefault(d => !d.IsCurrent)?.Id
            ?? Guid.Empty;
        var defaultDestinationName = destinations.FirstOrDefault(d => d.Id == defaultDestinationId)?.Name ?? "—";

        var freezePreview = BuildExpiryPreview(product?.AfterFreezingPolicy, today, "freezing", "FrozenAt");
        var thawPreview = BuildExpiryPreview(product?.AfterThawingPolicy, today, "thawing", "ThawedAt");

        var transitionFact = sourceIsFrozen
            ? (lot.FrozenAt is { } frozenAt ? $"frozen {clock.ToLocal(frozenAt):d MMM yyyy}" : null)
            : (lot.ThawedAt is { } thawedAt ? $"thawed {clock.ToLocal(thawedAt):d MMM yyyy}" : null);

        return new MoveSheetViewModel(
            entryId,
            detail.Name,
            lot.Quantity,
            lot.UnitCode,
            lot.LocationName ?? "—",
            sourceIsFrozen,
            lot.ExpiryDate is { } exp ? exp.ToString("d MMM yyyy") : "No expiry set",
            transitionFact,
            lot.ThawedAt is { } thawedAtDisplay ? clock.ToLocal(thawedAtDisplay).ToString("d MMM yyyy") : null,
            freezePreview,
            thawPreview,
            destinations,
            defaultDestinationId,
            $"Move {lot.Quantity.ToString("0.###")} {lot.UnitCode} → {defaultDestinationName}");
    }

    public async Task<AmendSheetViewModel?> GetAmendPreviewAsync(Guid productId, Guid entryId, CancellationToken ct = default)
    {
        var lineResult = await new GetCommittedLineByJournalIdQuery(entryId, sessions, tenant, clock).ExecuteAsync(ct);
        if (lineResult.IsFailure) return null;
        var line = lineResult.Value;

        var eligibility = await queries.GetAmendEligibilityAsync(productId, entryId, ct);
        if (eligibility is null) return null;

        var unitCode = (await catalog.GetUnitCodesAsync(ct)).GetValueOrDefault(line.UnitId, "?");
        var currency = await displayCurrency.GetAsync(ct);

        var blocked = eligibility.ClosedByCorrection || eligibility.Depleted;
        var blockedMessage = eligibility.ClosedByCorrection
            ? "This product has been recounted since the purchase; the amendment window is closed. Use a recount (Take Stock) instead."
            : eligibility.Depleted
                ? "This lot has been fully used up and can no longer be amended."
                : null;

        return new AmendSheetViewModel(
            entryId,
            blocked,
            blockedMessage,
            line.MerchantText,
            line.ReceiptDate.ToString("d MMM yyyy"),
            line.ReceiptText,
            line.Price,
            line.Quantity,
            line.AmendedQuantity,
            eligibility.ConsumedTotal,
            unitCode,
            MoneyDisplay.Symbol(currency));
    }

    public async Task<Result<StockEntryId>> AddStockAsync(
        Guid productId, decimal quantity, Guid unitId, Guid locationId, DateOnly? expiryDate, Guid userId, CancellationToken ct = default)
    {
        var expiry = expiryDate ?? await catalogProducts.DefaultExpiryDateAsync(productId, ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        return await new AddStockCommand(
            productId, quantity, unitId, locationId, userId, skuId: null,
            expiryDate: expiry, purchasedAt: today,
            stocks, catalog, clock, tenant, logger: addStockLogger).ExecuteAsync(ct);
    }

    public Task<Result<ConsumeOutcome>> ConsumeAsync(
        Guid productId, decimal amount, Guid unitId, StockReason reason, Guid? targetEntryId, Guid userId, CancellationToken ct = default) =>
        new ConsumeStockCommand(
            productId, amount, unitId, reason, userId, targetEntryId, sourceRef: null,
            stocks, rules, catalog, conversions, clock, tenant, logger: consumeLogger).ExecuteAsync(ct);

    public async Task<Result<ConsumeOutcome>?> DiscardLotAsync(Guid productId, Guid entryId, Guid userId, CancellationToken ct = default)
    {
        var detail = await queries.FindDetailAsync(productId, ct);
        var lot = detail?.Lots.FirstOrDefault(l => l.EntryId == StockEntryId.From(entryId));
        if (lot is null) return null;
        return await ConsumeAsync(productId, lot.Quantity, lot.UnitId, StockReason.Discarded, entryId, userId, ct);
    }

    public Task<Result<MarkOpenedOutcome>> MarkOpenedAsync(Guid productId, Guid entryId, CancellationToken ct = default) =>
        new MarkStockOpenedCommand(productId, entryId, stocks, catalog, clock, tenant, markOpenedLogger).ExecuteAsync(ct);

    public Task<Result<UnmarkOpenedOutcome>> UnmarkOpenedAsync(Guid productId, Guid entryId, CancellationToken ct = default) =>
        new UnmarkStockOpenedCommand(productId, entryId, stocks, clock, tenant, unmarkOpenedLogger).ExecuteAsync(ct);

    public Task<Result<TransferOutcome>> MoveLotAsync(
        Guid productId, Guid entryId, Guid destinationLocationId, decimal quantity, CancellationToken ct = default) =>
        new TransferStockCommand(
            productId, entryId, destinationLocationId, quantity,
            stocks, catalog, clock, tenant, transferLogger).ExecuteAsync(ct);

    public Task<Result> SetThresholdAsync(Guid productId, decimal? threshold, CancellationToken ct = default) =>
        new SetLowStockThresholdCommand(productId, threshold, rules, catalog, clock, tenant, thresholdLogger).ExecuteAsync(ct);

    public async Task<Result<string>> SetPriceAsync(
        Guid productId, decimal price, decimal quantity, Guid unitId, Guid userId, CancellationToken ct = default)
    {
        var product = await catalog.FindProductAsync(productId, ct);
        if (product is null) return Result<string>.Failure(Error.NotFound);
        if (!product.CanHoldStock)
            return Result<string>.Failure(new Error("Inventory.ParentCannotRecordPrice", ParentPriceHint));

        var result = await new RecordObservationCommand(
            productId, skuId: null, price, quantity, unitId,
            merchantText: null, sourceRef: null, clock.UtcNow, userId, PriceSource.Manual,
            priceRepository, priceCalculator, tenant, priceLogger).ExecuteAsync(ct);
        if (result.IsFailure)
            return Result<string>.Failure(result.Error);

        return Result<string>.Success(await BuildPriceDisplayAsync(productId, product, parentRollup: null, ct));
    }

    public async Task<Result<string>?> AmendPurchaseAsync(
        Guid productId, Guid entryId, decimal correctedQuantity, Guid userId, CancellationToken ct = default)
    {
        var lineResult = await new GetCommittedLineByJournalIdQuery(entryId, sessions, tenant, clock).ExecuteAsync(ct);
        if (lineResult.IsFailure) return null;

        var result = await new AmendCommittedLineCommand(
            lineResult.Value.ImportLineId, correctedQuantity, userId,
            sessions, amendStock, amendPrice, clock, tenant, amendLogger).ExecuteAsync(ct);
        if (result.IsFailure)
            return Result<string>.Failure(result.Error);

        var unitCode = (await catalog.GetUnitCodesAsync(ct)).GetValueOrDefault(lineResult.Value.UnitId, "?");
        return Result<string>.Success($"Purchase entry fixed — now {correctedQuantity.ToString("0.###")} {unitCode}");
    }

    public async Task<(IReadOnlyDictionary<Guid, ProvenanceChip> Chips, IReadOnlyDictionary<Guid, Guid> AmendableLines)>
        LoadChipsAndAmendableAsync(ProductStockDetail detail, CancellationToken ct = default)
    {
        var candidates = detail.History
            .Where(h => h.SourceType is StockSourceType.Intake or StockSourceType.Cook)
            .Select(h => (h.JournalId, h.SourceType!.Value, h.SourceRef))
            .ToList();
        var chips = await provenance.ResolveAsync(candidates, ct);

        var purchaseEntryIds = detail.History
            .Where(h => h.Reason == StockReason.Purchase && h.SourceType == StockSourceType.Intake)
            .Select(h => h.StockEntryId)
            .Distinct()
            .ToList();
        var amendable = purchaseEntryIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await amendableLineReader.ResolveAsync(purchaseEntryIds, ct);

        return (chips, amendable);
    }

    private async Task<StatsPanelViewModel?> BuildStatsAsync(
        Guid productId,
        CatalogProductInfo? catalogProduct,
        (PriceRollupProduct Context, Func<Guid, decimal, Guid, Guid, CancellationToken, Task<Result<decimal>>> Convert)? parentRollup,
        CancellationToken ct)
    {
        var isParent = catalogProduct is not null && !catalogProduct.CanHoldStock;
        IReadOnlyList<PriceHistoryPoint> priceHistory;
        if (isParent)
        {
            priceHistory = parentRollup is null
                ? []
                : (await PriceHistoryRollup.ForProductAsync(pricingQueries, parentRollup.Value.Context, parentRollup.Value.Convert, ct)).Points;
        }
        else
        {
            priceHistory = await pricingQueries.PriceHistoryAsync(productId, ct);
        }

        var consumption = await queries.GetConsumptionStatsAsync(productId, ct);
        var showPriceHistory = priceHistory.Count >= MinPricePointsForSparkline;
        if (!showPriceHistory && consumption is null)
            return null;

        string currency = "";
        decimal? displayMedianUnitPrice = null;
        string? displayMedianUnitCode = null;
        if (showPriceHistory)
        {
            currency = await displayCurrency.GetAsync(ct);
            if (PriceHistoryStats.Median(priceHistory) is { } normalizedMedian && catalogProduct is not null)
            {
                var unit = await units.FindAsync(UnitId.From(catalogProduct.DefaultUnitId), ct);
                if (unit is { FactorToBase: > 0 } && !string.IsNullOrWhiteSpace(unit.Code))
                {
                    displayMedianUnitPrice = normalizedMedian * unit.FactorToBase;
                    displayMedianUnitCode = unit.Code;
                }
            }
        }

        return new StatsPanelViewModel(
            showPriceHistory ? priceHistory : [],
            displayMedianUnitPrice,
            displayMedianUnitCode,
            currency,
            consumption?.DaysOfSupply,
            consumption?.WasteRate);
    }

    private async Task<string> BuildPriceDisplayAsync(
        Guid productId,
        CatalogProductInfo? catalogProduct,
        (PriceRollupProduct Context, Func<Guid, decimal, Guid, Guid, CancellationToken, Task<Result<decimal>>> Convert)? parentRollup,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        if (catalogProduct is not null && !catalogProduct.CanHoldStock)
        {
            if (parentRollup is null) return "No price recorded yet";
            var parentCurrency = await displayCurrency.GetAsync(ct);
            var parentUnits = await catalog.GetUnitCodesAsync(ct);
            var candidate = await EffectivePriceRollup.SelectAsync(
                pricingQueries, parentRollup.Value.Context, today, parentRollup.Value.Convert, ct);
            if (candidate is null) return "No price recorded yet";
            return $"{MoneyDisplay.Format(candidate.Observation.Price, parentCurrency)} for {candidate.ConvertedQuantity:0.###} {parentUnits.GetValueOrDefault(candidate.RequestedUnitId, "?")}";
        }

        var observation = await pricingQueries.EffectivePriceAsync(productId, today, ct);
        if (observation is null) return "No price recorded yet";

        var currency = await displayCurrency.GetAsync(ct);
        var unitCodes = await catalog.GetUnitCodesAsync(ct);
        var unitCode = unitCodes.GetValueOrDefault(observation.UnitId, "?");
        return $"{MoneyDisplay.Format(observation.Price, currency)} for {observation.Quantity.ToString("0.###")} {unitCode}";
    }

    private async Task<(PriceRollupProduct Context, Func<Guid, decimal, Guid, Guid, CancellationToken, Task<Result<decimal>>> Convert)?>
        BuildParentPriceRollupAsync(Guid productId, CancellationToken ct)
    {
        var parent = await productRepository.FindAsync(ProductId.From(productId), ct);
        var variants = parent is null ? [] : await productRepository.ListVariantsAsync(parent.Id, ct);
        var live = variants.Where(v => !v.IsArchived).ToList();
        if (parent is null || live.Count == 0) return null;

        var context = new PriceRollupProduct(
            productId,
            parent.DefaultUnitId.Value,
            IsParent: true,
            live.Select(v => new PriceRollupVariant(v.Id.Value, v.DefaultUnitId.Value)).ToList());

        Func<Guid, decimal, Guid, Guid, CancellationToken, Task<Result<decimal>>> convert = async
            (variantId, amount, from, to, token) =>
                (await conversions.ForProductAsync(variantId, token)).Convert(amount, from, to);

        return (context, convert);
    }

    private static MoveExpiryPreview BuildExpiryPreview(
        ExpiryTransitionPolicy? policy,
        DateOnly today,
        string transition,
        string timestampName) =>
        policy switch
        {
            ExpiryTransitionPolicy.Never => new MoveExpiryPreview(
                MoveExpiryPreviewKind.Never,
                null,
                $"This product rule never expires after {transition}."),
            ExpiryTransitionPolicy.Days days => new MoveExpiryPreview(
                MoveExpiryPreviewKind.Days,
                today.AddDays(days.Value).ToString("d MMM yyyy"),
                $"{days.Value}-day after-{transition} default, counted from today."),
            _ => new MoveExpiryPreview(
                MoveExpiryPreviewKind.Unchanged,
                null,
                $"This product could not be loaded — the expiry is left as-is. {timestampName} is still recorded."),
        };

    public static string FormatRelativeWhen(DateTimeOffset local, DateTimeOffset nowLocal)
    {
        var date = DateOnly.FromDateTime(local.DateTime);
        var today = DateOnly.FromDateTime(nowLocal.DateTime);
        var day = date == today ? "Today"
            : date == today.AddDays(-1) ? "Yesterday"
            : local.ToString("d MMM");
        return $"{day} {local:HH:mm}";
    }

    public static string? BuildConsumeNotice(ConsumeOutcome outcome)
    {
        var parts = new List<string>();
        if (outcome.HasShortfall)
            parts.Add($"Consumed what was available — {outcome.ShortfallAmount:0.###} could not be satisfied.");
        foreach (var opened in outcome.AutoOpened)
        {
            parts.Add(opened.DefaultApplied
                ? $"Marked opened — now expires {opened.ExpiryDate:d MMM yyyy}."
                : "Marked opened — expiry unchanged.");
        }
        return parts.Count > 0 ? string.Join(" ", parts) : null;
    }

    public static string FormatMarkOpenedToast(MarkOpenedOutcome outcome) =>
        outcome.DefaultApplied
            ? $"Opened — now expires {outcome.ExpiryDate:d MMM yyyy}"
            : "Opened — expiry unchanged";

    public static string FormatUnmarkedToast(UnmarkOpenedOutcome outcome) =>
        outcome.ExpiryDate is { } expiry
            ? $"Unmarked — expiry stays {expiry:d MMM yyyy}"
            : "Unmarked — no expiry set";
}
