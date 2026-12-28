using System.Text.RegularExpressions;
using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Pantry;

public sealed record TakeStockLocationsData(
    DateTimeOffset NowUtc,
    IReadOnlyList<TakeStockLocationRow> Locations,
    int NoLocationCount);

public sealed record TakeStockWalkData(
    Guid LocationId,
    string? LocationName,
    DateTimeOffset? LastCountedAt,
    string CountedAgoText,
    IReadOnlyList<TakeStockLocationProductRow> Rows,
    IReadOnlyList<Unit> Units,
    IReadOnlyList<Product> Groups,
    IReadOnlyList<Category> Categories,
    IReadOnlyList<TakeStockLocationRow> Locations);

public sealed record TakeStockCountInput(
    Guid ProductId,
    decimal CountedValue,
    string? CountedUnitId,
    string? Reason,
    DateOnly? ExpiryDate);

public sealed record TakeStockCountResultRow(
    Guid ProductId,
    bool IsSuccess,
    string? Error,
    bool NeedsConversion = false,
    Guid? FromUnitId = null,
    string? FromUnitCode = null,
    Guid? ToUnitId = null,
    string? ToUnitCode = null);

public sealed record TakeStockSaveCountsOutcome(
    IReadOnlyList<TakeStockCountResultRow> Results,
    string? CountedAgo);

public sealed record TakeStockLotAdjustmentInput(
    Guid? EntryId,
    decimal Amount,
    Guid UnitId,
    string? Reason,
    DateOnly? ExpiryDate,
    bool SetExpiry);

public sealed record TakeStockLotAdjustResultRow(
    Guid? EntryId,
    bool IsSuccess,
    string? Error);

public sealed record TakeStockSaveLotsOutcome(
    IReadOnlyList<TakeStockLotAdjustResultRow> Results,
    string? CountedAgo);

public sealed record TakeStockAddItemInput(
    string? Name,
    Guid DefaultUnitId,
    decimal CountedValue,
    Guid? CountedUnitId,
    string? NewGroupId,
    string? NewGroupName,
    Guid? CategoryId,
    Guid? DefaultLocationId,
    DateOnly? ExpiryDate,
    decimal? ConversionFactor);

public sealed record TakeStockAddItemOutcome(
    bool IsSuccess,
    string? ErrorCode = null,
    string? Error = null,
    bool NeedsConversion = false,
    Guid? FromUnitId = null,
    string? FromUnitCode = null,
    Guid? ToUnitId = null,
    string? ToUnitCode = null,
    Guid? ProductId = null,
    string? ProductName = null,
    string? UnitCode = null,
    Guid? UnitId = null,
    decimal CountedValue = 0m);

public sealed record TakeStockNoLocationData(
    IReadOnlyList<TakeStockNoLocationRow> Rows,
    IReadOnlyList<TakeStockLocationRow> Locations);

public sealed record TakeStockNoLocationSaveInput(
    Guid ProductId,
    Guid LocationId,
    decimal CountedValue,
    Guid CountedUnitId);

public sealed record TakeStockNoLocationResultRow(
    Guid ProductId,
    bool IsSuccess,
    string? Error);

/// <summary>
/// Stock counting service for <c>/api/v1/take-stock/*</c> Minimal APIs. Fixes both confirmed bugs:
/// (1) Lot-only saves run best-effort <see cref="VoidDeferredUnitGapLines"/> and
/// <see cref="ITakeStockCatalogWriter.MarkLocationCountedAsync"/>, returning <c>CountedAgo</c>;
/// (2) Inline product creation forwards <c>DefaultLocationId</c> across all 3 creation paths.
/// </summary>
public sealed class TakeStockService(
    ITakeStockReader reader,
    ITakeStockCatalogWriter catalogWriter,
    IUnitRepository unitRepository,
    IProductRepository productRepository,
    ICategoryRepository categoryRepository,
    IProductStockRepository stocks,
    IProductConversionProvider conversions,
    IClock clock,
    ITenantContext tenant,
    VoidDeferredUnitGapLines voidDeferredUnitGaps,
    ILogger<TakeStockService> logger,
    ILogger<SaveLotAdjustmentsCommand> saveLotsLogger,
    ILogger<AddCountedItemCommand> addCountedItemLogger,
    ILogger<RecordCountCommand> countLogger)
{
    private const string UnresolvableConversionCode = "Catalog.UnresolvableConversion";

    private static readonly Regex GuidToken = new(
        @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    public async Task<TakeStockLocationsData> GetLocationsAsync(CancellationToken ct = default)
    {
        var nowUtc = clock.UtcNow;
        var locations = await reader.ListLocationsAsync(ct);
        var noLoc = await reader.ListNoLocationRowsAsync(ct);
        return new TakeStockLocationsData(nowUtc, locations, noLoc.Count);
    }

    public async Task<TakeStockWalkData> GetWalkAsync(Guid locationId, CancellationToken ct = default)
    {
        var locations = await reader.ListLocationsAsync(ct);
        var match = locations.FirstOrDefault(l => l.LocationId == locationId);
        var countedAgo = TakeStockDisplay.CountedAgo(match?.LastCountedAt, clock.UtcNow);
        var rows = await reader.ListLocationRowsAsync(locationId, ct);
        var units = await unitRepository.ListAsync(ct);
        var allProducts = await productRepository.ListActiveAsync(ct);
        var groups = allProducts
            .Where(p => p.IsParent)
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var categories = (await categoryRepository.ListActiveAsync(ct))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var sortedLocations = locations
            .OrderBy(l => l.LocationName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new TakeStockWalkData(
            locationId,
            match?.LocationName,
            match?.LastCountedAt,
            countedAgo,
            rows,
            units,
            groups,
            categories,
            sortedLocations);
    }

    public async Task<IReadOnlyList<TakeStockProductMatch>> SearchProductsAsync(
        string? query,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        return await reader.SearchProductsAsync(query.Trim(), ct);
    }

    public Task<IReadOnlyList<TakeStockLotRow>> ListLotsAsync(
        Guid productId,
        Guid locationId,
        CancellationToken ct = default) =>
        reader.ListLotsAsync(productId, locationId, ct);

    public async Task<Result<TakeStockSaveCountsOutcome>> SaveCountsAsync(
        Guid locationId,
        IReadOnlyList<TakeStockCountInput> items,
        Guid userId,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var invalidItems = new List<TakeStockCountInput>();
        var validItems = new List<CountItem>();
        var needsConversionResults = new List<TakeStockCountResultRow>();
        Dictionary<Guid, string>? unitCodesById = null;

        foreach (var i in items)
        {
            if (!Guid.TryParse(i.CountedUnitId, out var unitId) || unitId == Guid.Empty)
            {
                invalidItems.Add(i);
                continue;
            }

            var product = await productRepository.FindAsync(ProductId.From(i.ProductId), ct);
            IQuantityConverter? converter = null;
            if (product is not null && unitId != product.DefaultUnitId.Value)
            {
                var defaultUnitId = product.DefaultUnitId.Value;
                converter = await conversions.ForProductAsync(i.ProductId, ct);
                if (converter.Convert(1m, unitId, defaultUnitId).IsFailure)
                {
                    unitCodesById ??= (await unitRepository.ListAsync(ct))
                        .ToDictionary(u => u.Id.Value, u => u.Code);

                    needsConversionResults.Add(new TakeStockCountResultRow(
                        i.ProductId,
                        IsSuccess: false,
                        Error: "This unit needs a conversion factor before it can be recorded.",
                        NeedsConversion: true,
                        FromUnitId: unitId,
                        FromUnitCode: unitCodesById.GetValueOrDefault(unitId, "?"),
                        ToUnitId: defaultUnitId,
                        ToUnitCode: unitCodesById.GetValueOrDefault(defaultUnitId, "?")));
                    continue;
                }
            }

            var lotsAtLocation = await reader.ListLotsAsync(i.ProductId, locationId, ct);
            if (lotsAtLocation.Count > 0)
            {
                converter ??= await conversions.ForProductAsync(i.ProductId, ct);
                var badLot = lotsAtLocation.FirstOrDefault(l =>
                    l.UnitId != unitId && converter.Convert(l.Quantity, l.UnitId, unitId).IsFailure);

                if (badLot is not null)
                {
                    unitCodesById ??= (await unitRepository.ListAsync(ct))
                        .ToDictionary(u => u.Id.Value, u => u.Code);

                    needsConversionResults.Add(new TakeStockCountResultRow(
                        i.ProductId,
                        IsSuccess: false,
                        Error: "This unit needs a conversion factor before it can be recorded.",
                        NeedsConversion: true,
                        FromUnitId: badLot.UnitId,
                        FromUnitCode: unitCodesById.GetValueOrDefault(badLot.UnitId, "?"),
                        ToUnitId: unitId,
                        ToUnitCode: unitCodesById.GetValueOrDefault(unitId, "?")));
                    continue;
                }
            }

            validItems.Add(new CountItem(
                i.ProductId,
                locationId,
                i.CountedValue,
                unitId,
                ParseReason(i.Reason),
                ExpiryDate: i.ExpiryDate));
        }

        var perRowResults = new List<TakeStockCountResultRow>();

        foreach (var invalid in invalidItems)
        {
            perRowResults.Add(new TakeStockCountResultRow(
                invalid.ProductId,
                IsSuccess: false,
                Error: "Unit is required — please select a unit before saving."));
        }

        perRowResults.AddRange(needsConversionResults);

        var anyCountRecorded = false;
        if (validItems.Count > 0)
        {
            var cmd = new SaveCountsCommand(validItems, userId, stocks, conversions, clock, tenant, countLogger);
            var result = await cmd.ExecuteAsync(ct);

            if (result.IsFailure)
            {
                logger.LogWarning(
                    "SaveCounts failed at location {LocationId}: {ErrorCode}.", locationId, result.Error.Code);
                return result.Error;
            }

            foreach (var counted in result.Value.Where(r => r.IsSuccess))
            {
                try
                {
                    await voidDeferredUnitGaps.ExecuteAsync(counted.ProductId, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "Voiding deferred unit-gap consume lines after Take Stock counts for product {ProductId} at location {LocationId} failed.",
                        counted.ProductId, locationId);
                }
            }

            anyCountRecorded = result.Value.Any(r => r.IsSuccess);

            if (result.Value.Any(r => !r.IsSuccess && r.FailureReason?.Code == UnresolvableConversionCode))
                unitCodesById ??= (await unitRepository.ListAsync(ct)).ToDictionary(u => u.Id.Value, u => u.Code);

            perRowResults.AddRange(result.Value.Select(r => new TakeStockCountResultRow(
                r.ProductId,
                r.IsSuccess,
                r.IsSuccess ? null : DescribeFailure(r.FailureReason, unitCodesById))));
        }

        string? countedAgo = null;
        if (anyCountRecorded)
        {
            countedAgo = await TryMarkLocationCountedAsync(locationId, "Save", ct);
        }

        return new TakeStockSaveCountsOutcome(perRowResults, countedAgo);
    }

    public async Task<Result<TakeStockSaveLotsOutcome>> SaveLotsAsync(
        Guid locationId,
        Guid productId,
        IReadOnlyList<TakeStockLotAdjustmentInput> adjustments,
        Guid userId,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var items = adjustments
            .Select(a => new LotAdjustItem(
                a.EntryId,
                a.Amount,
                a.UnitId,
                ParseReason(a.Reason),
                a.ExpiryDate,
                a.SetExpiry))
            .ToList();

        var cmd = new SaveLotAdjustmentsCommand(
            productId, locationId, items, userId, stocks, conversions, clock, tenant, saveLotsLogger);
        var result = await cmd.ExecuteAsync(ct);

        if (result.IsFailure)
        {
            logger.LogWarning(
                "SaveLotAdjustments failed for product {ProductId} at location {LocationId}: {ErrorCode}.",
                productId, locationId, result.Error.Code);
            return result.Error;
        }

        var outcome = result.Value;
        if (!outcome.IsSuccess && outcome.Results.Count == 0)
        {
            logger.LogWarning(
                "SaveLotAdjustments batch-level failure for product {ProductId} at location {LocationId}: {ErrorCode}.",
                productId, locationId, outcome.FailureReason?.Code);
            return outcome.FailureReason ?? Error.Custom("TakeStock.SaveLotsFailed", "Failed to save lot adjustments.");
        }

        Dictionary<Guid, string>? lotsUnitCodesById = null;
        if (outcome.Results.Any(r => !r.IsSuccess && r.FailureReason?.Code == UnresolvableConversionCode))
            lotsUnitCodesById = (await unitRepository.ListAsync(ct)).ToDictionary(u => u.Id.Value, u => u.Code);

        var responseItems = outcome.Results
            .Select(r => new TakeStockLotAdjustResultRow(
                r.EntryId,
                r.IsSuccess,
                r.IsSuccess ? null : DescribeFailure(r.FailureReason, lotsUnitCodesById)))
            .ToList();

        // Bug 1 fix: lot-only saves also count as observing reality for this product & location.
        // Run best-effort VoidDeferredUnitGapLines + MarkLocationCountedAsync when any lot succeeded.
        string? countedAgo = null;
        if (outcome.Results.Any(r => r.IsSuccess))
        {
            try
            {
                await voidDeferredUnitGaps.ExecuteAsync(productId, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Voiding deferred unit-gap consume lines after Take Stock lot adjustments for product {ProductId} at location {LocationId} failed.",
                    productId, locationId);
            }

            countedAgo = await TryMarkLocationCountedAsync(locationId, "SaveLots", ct);
        }

        return new TakeStockSaveLotsOutcome(responseItems, countedAgo);
    }

    public async Task<Result<string>> CompleteLocationAsync(Guid locationId, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        try
        {
            await catalogWriter.MarkLocationCountedAsync(locationId, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Marking location {LocationId} counted (zero-change completion) failed.", locationId);
            return Error.Custom("TakeStock.CompleteFailed", "Failed to record walk completion.");
        }

        logger.LogInformation("Completed zero-change Take Stock walk at location {LocationId}.", locationId);
        return TakeStockDisplay.CountedAgo(clock.UtcNow, clock.UtcNow);
    }

    public async Task<TakeStockAddItemOutcome> AddItemAsync(
        Guid locationId,
        TakeStockAddItemInput input,
        Guid userId,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return new TakeStockAddItemOutcome(false, Error.Unauthorized.Code, Error.Unauthorized.Description);

        if (string.IsNullOrWhiteSpace(input.Name))
            return new TakeStockAddItemOutcome(false, "TakeStock.MissingName", "Name is required.");

        if (input.CountedValue < 0m)
            return new TakeStockAddItemOutcome(false, "TakeStock.NegativeCount", "Opening count cannot be negative.");

        var name = input.Name.Trim();
        var unitId = input.DefaultUnitId;
        var countUnit = input.CountedUnitId is { } cid && cid != Guid.Empty ? cid : unitId;
        var newGroupId = input.NewGroupId?.Trim() ?? string.Empty;
        var newGroupName = input.NewGroupName?.Trim() ?? string.Empty;

        if (unitId == Guid.Empty)
            return new TakeStockAddItemOutcome(false, "TakeStock.MissingUnit", "Pick a default unit for this item.");

        if (countUnit != unitId && input.ConversionFactor is > 0m
            && await unitRepository.FindAsync(UnitId.From(countUnit), ct) is null)
        {
            return new TakeStockAddItemOutcome(false, "TakeStock.UnknownUnit", "That unit no longer exists — pick another.");
        }

        if (countUnit != unitId && input.ConversionFactor is <= 0m)
        {
            var badFactorUnits = await unitRepository.ListAsync(ct);
            return new TakeStockAddItemOutcome(
                IsSuccess: false,
                ErrorCode: "needs_conversion",
                Error: "Enter a conversion factor greater than zero.",
                NeedsConversion: true,
                FromUnitId: countUnit,
                FromUnitCode: badFactorUnits.FirstOrDefault(u => u.Id.Value == countUnit)?.Code ?? "?",
                ToUnitId: unitId,
                ToUnitCode: badFactorUnits.FirstOrDefault(u => u.Id.Value == unitId)?.Code ?? "?");
        }

        if (input.CountedValue > 0m && countUnit != unitId && input.ConversionFactor is null)
        {
            var gateConverter = await conversions.ForProductAsync(Guid.Empty, ct);
            if (gateConverter.Convert(1m, countUnit, unitId).IsFailure)
            {
                var gateUnits = await unitRepository.ListAsync(ct);
                return new TakeStockAddItemOutcome(
                    IsSuccess: false,
                    ErrorCode: "needs_conversion",
                    Error: "This unit needs a conversion factor before it can be recorded.",
                    NeedsConversion: true,
                    FromUnitId: countUnit,
                    FromUnitCode: gateUnits.FirstOrDefault(u => u.Id.Value == countUnit)?.Code ?? "?",
                    ToUnitId: unitId,
                    ToUnitCode: gateUnits.FirstOrDefault(u => u.Id.Value == unitId)?.Code ?? "?");
            }
        }

        Result<Guid> result;

        if (!string.IsNullOrEmpty(newGroupId) && Guid.TryParse(newGroupId, out var parentGroupId))
        {
            result = await CreateAndCountAsync(
                locationId,
                createAsync: ct2 => catalogWriter.CreateTrackedVariantAsync(
                    parentGroupId, name,
                    unitOverride: unitId == Guid.Empty ? null : unitId,
                    categoryOverride: input.CategoryId,
                    locationOverride: input.DefaultLocationId,
                    ct2),
                countedValue: input.CountedValue,
                countUnit: countUnit,
                defaultUnit: unitId,
                userId: userId,
                expiryDate: input.ExpiryDate,
                conversionFactor: input.ConversionFactor,
                ct: ct);
        }
        else if (!string.IsNullOrEmpty(newGroupName))
        {
            result = await CreateAndCountAsync(
                locationId,
                createAsync: ct2 => catalogWriter.CreateTrackedGroupedProductAsync(
                    newGroupName, name,
                    defaultUnitId: unitId,
                    categoryId: input.CategoryId,
                    defaultLocationId: input.DefaultLocationId,
                    ct2),
                countedValue: input.CountedValue,
                countUnit: countUnit,
                defaultUnit: unitId,
                userId: userId,
                expiryDate: input.ExpiryDate,
                conversionFactor: input.ConversionFactor,
                ct: ct);
        }
        else
        {
            var cmd = new AddCountedItemCommand(
                name, unitId, locationId,
                input.CountedValue, countUnit,
                userId, catalogWriter, stocks, conversions, clock, tenant,
                categoryId: input.CategoryId,
                defaultLocationId: input.DefaultLocationId,
                expiryDate: input.ExpiryDate,
                conversionFactor: input.ConversionFactor,
                logger: addCountedItemLogger, countLogger: countLogger);
            result = await cmd.ExecuteAsync(ct);
        }

        if (result.IsFailure)
        {
            logger.LogWarning(
                "AddCountedItem failed for product '{ProductName}' at location {LocationId}: {ErrorCode}.",
                name, locationId, result.Error.Code);
            return new TakeStockAddItemOutcome(false, result.Error.Code, result.Error.Description);
        }

        var productId = result.Value;
        logger.LogInformation("Added Take Stock product {ProductId} at location {LocationId}.", productId, locationId);
        var units = await unitRepository.ListAsync(ct);
        var unitCode = units.FirstOrDefault(u => u.Id.Value == countUnit)?.Code ?? "?";

        return new TakeStockAddItemOutcome(
            IsSuccess: true,
            ProductId: productId,
            ProductName: name,
            UnitCode: unitCode,
            UnitId: countUnit,
            CountedValue: input.CountedValue);
    }

    public async Task<Result> AddConversionAsync(
        Guid locationId,
        Guid productId,
        Guid fromUnitId,
        Guid toUnitId,
        decimal factor,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        if (productId == Guid.Empty || fromUnitId == Guid.Empty || toUnitId == Guid.Empty)
            return Error.Custom("TakeStock.ConversionInvalidIds", "productId, fromUnitId, and toUnitId are required.");

        if (factor <= 0m)
            return Error.Custom("TakeStock.ConversionInvalidFactor", "Enter a conversion factor greater than zero.");

        try
        {
            await catalogWriter.AddConversionAsync(productId, fromUnitId, toUnitId, factor, ct);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex,
                "AddConversion failed for product {ProductId} ({FromUnitId}→{ToUnitId}) at location {LocationId}.",
                productId, fromUnitId, toUnitId, locationId);
            return Error.Custom("TakeStock.ConversionFailed", ex.Message);
        }

        logger.LogInformation(
            "Added Take Stock conversion for product {ProductId} ({FromUnitId}→{ToUnitId}) at location {LocationId}.",
            productId, fromUnitId, toUnitId, locationId);
        return Result.Success();
    }

    public async Task<TakeStockNoLocationData> GetNoLocationAsync(CancellationToken ct = default)
    {
        var rows = await reader.ListNoLocationRowsAsync(ct);
        var locations = await reader.ListLocationsAsync(ct);
        return new TakeStockNoLocationData(rows, locations);
    }

    public async Task<Result<IReadOnlyList<TakeStockNoLocationResultRow>>> SaveNoLocationAsync(
        IReadOnlyList<TakeStockNoLocationSaveInput> items,
        Guid userId,
        CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return Error.Unauthorized;

        var results = new List<TakeStockNoLocationResultRow>(items.Count);
        var queue = await GetNoLocationAsync(ct);
        var unitsByProduct = queue.Rows.ToDictionary(row => row.ProductId, row => row.DisplayUnitId);
        var locations = queue.Locations.Select(location => location.LocationId).ToHashSet();

        foreach (var item in items)
        {
            // Setting a default removes the product from this queue. Reject invalid and
            // stale rows before that write, including counts in a non-default unit.
            var validationError = item switch
            {
                _ when !locations.Contains(item.LocationId) => "Choose an available location.",
                { CountedValue: < 0m } => "Opening count cannot be negative.",
                { CountedValue: > 0m } when item.CountedUnitId == Guid.Empty => "A unit is required to record a count.",
                _ when !unitsByProduct.ContainsKey(item.ProductId) => "This product is no longer waiting to be filed.",
                { CountedValue: > 0m } when item.CountedUnitId != unitsByProduct[item.ProductId] =>
                    "Use the product's default unit to record its opening count.",
                _ => null,
            };
            if (validationError is not null)
            {
                results.Add(new TakeStockNoLocationResultRow(item.ProductId, false, validationError));
                continue;
            }

            try
            {
                await catalogWriter.SetDefaultLocationAsync(item.ProductId, item.LocationId, ct);
                unitsByProduct.Remove(item.ProductId);

                if (item.CountedValue > 0m)
                {
                    var cmd = new RecordCountCommand(
                        item.ProductId,
                        item.LocationId,
                        item.CountedValue,
                        item.CountedUnitId,
                        StockReason.Correction,
                        userId,
                        stocks,
                        conversions,
                        clock,
                        tenant,
                        logger: countLogger);

                    var countResult = await cmd.ExecuteAsync(ct);
                    if (countResult.IsFailure)
                    {
                        results.Add(new TakeStockNoLocationResultRow(
                            item.ProductId, false, countResult.Error.Description));
                        continue;
                    }

                    try
                    {
                        await voidDeferredUnitGaps.ExecuteAsync(item.ProductId, ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex,
                            "Voiding deferred unit-gap consume lines after a No-location count for product {ProductId} failed.",
                            item.ProductId);
                    }
                }

                logger.LogInformation("Filed Take Stock product {ProductId} at location {LocationId}.",
                    item.ProductId, item.LocationId);
                results.Add(new TakeStockNoLocationResultRow(item.ProductId, true, null));
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "Filing Take Stock product {ProductId} at location {LocationId} failed.",
                    item.ProductId, item.LocationId);
                results.Add(new TakeStockNoLocationResultRow(item.ProductId, false, ex.Message));
            }
        }

        return results;
    }

    private async Task<string?> TryMarkLocationCountedAsync(Guid locationId, string context, CancellationToken ct)
    {
        try
        {
            await catalogWriter.MarkLocationCountedAsync(locationId, ct);
            logger.LogInformation("Marked location {LocationId} counted after {Context}.", locationId, context);
            return TakeStockDisplay.CountedAgo(clock.UtcNow, clock.UtcNow);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Marking location {LocationId} counted after {Context} failed.", locationId, context);
            return null;
        }
    }

    private async Task<Result<Guid>> CreateAndCountAsync(
        Guid locationId,
        Func<CancellationToken, Task<Guid>> createAsync,
        decimal countedValue,
        Guid countUnit,
        Guid defaultUnit,
        Guid userId,
        CancellationToken ct,
        DateOnly? expiryDate = null,
        decimal? conversionFactor = null)
    {
        Guid productId;
        try
        {
            productId = await createAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Inline add (group-aware) create failed at location {LocationId}.", locationId);
            return Error.Custom("Inventory.InlineAddFailed", ex.Message);
        }

        if (conversionFactor is { } factor && countUnit != defaultUnit)
        {
            try
            {
                await catalogWriter.AddConversionAsync(productId, countUnit, defaultUnit, factor, ct);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                logger.LogWarning(ex,
                    "Inline add (group-aware) conversion persist failed for product {ProductId} ({FromUnitId}→{ToUnitId}) at location {LocationId}.",
                    productId, countUnit, defaultUnit, locationId);
                return Error.Custom("Inventory.InlineAddFailed", ex.Message);
            }
        }

        if (countedValue > 0m)
        {
            var countCmd = new RecordCountCommand(
                productId, locationId, countedValue, countUnit,
                StockReason.Correction, userId, stocks, conversions, clock, tenant,
                expiryDate: expiryDate, logger: countLogger);

            var countResult = await countCmd.ExecuteAsync(ct);
            if (countResult.IsFailure)
                return countResult.Error;
        }

        return productId;
    }

    private static string? DescribeFailure(Error? error, IReadOnlyDictionary<Guid, string>? unitCodesById)
    {
        if (error is null) return null;
        if (error.Code != UnresolvableConversionCode || unitCodesById is null)
            return error.Description;

        return GuidToken.Replace(error.Description, m =>
            Guid.TryParse(m.Value, out var id) && unitCodesById.TryGetValue(id, out var code) ? code : m.Value);
    }

    private static StockReason ParseReason(string? reason) => reason switch
    {
        "Consumed" => StockReason.Consumed,
        "Discarded" => StockReason.Discarded,
        _ => StockReason.Correction,
    };
}
