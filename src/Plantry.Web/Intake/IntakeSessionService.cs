using Plantry.Identity.Services;
using Plantry.Pantry.Domain;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.Planning.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Intake;

public sealed record SessionLineView(
    Guid ImportLineId,
    int LineNo,
    string ReceiptText,
    string ProductLabel,
    Guid? ProductId,
    string? ProductLinkKind,
    bool IsNewProduct,
    bool HasEachEstimate,
    string QuantityDisplay,
    string PriceDisplay,
    bool IsDismissed,
    decimal? Quantity = null,
    decimal? AmendedQuantity = null,
    string? AmendedQuantityDisplay = null,
    DateTimeOffset? AmendedAt = null,
    decimal? Price = null,
    bool AssociationFlagged = false);

public sealed record IntakeSessionView(
    Guid Id, string SourceType, string? MerchantText, DateOnly ResolvedPurchaseDate, DateTimeOffset ScannedAtLocal,
    string CommitRecencyText, string ScannedByName, string DisplayCurrency, string CurrencySymbol,
    int ItemsAdded, decimal StockedValue, decimal? Subtotal, decimal? Tax, decimal? Total, string? ReceiptNumber,
    string? PaymentDescriptor, IReadOnlyList<SessionLineView> Lines);

public sealed class IntakeSessionService(
    IImportSessionRepository sessions,
    IProductRepository products,
    IUnitRepository units,
    IProductStockRepository stocks,
    Plantry.Identity.Application.IHouseholdMemberReader members,
    ITenantContext tenant,
    DisplayCurrencyAccessor displayCurrency,
    IClock clock,
    ILogger<IntakeSessionService> logger)
{
    public CommittedSessionDetail Detail { get; private set; } = null!;
    public ImportStatus? Status { get; private set; }

    public async Task<Result> FlagAssociationAsync(Guid id, Guid lineId, CancellationToken ct)
    {
        Result Reject(Error error)
        {
            logger.LogWarning("Association flag rejected session {SessionId} line {LineId}. Error: {ErrorCode}.",
                id, lineId, error.Code);
            return error;
        }

        if (tenant.HouseholdId is not { } household)
            return Reject(Error.Unauthorized);
        var session = await sessions.FindAsync(ImportSessionId.From(id), ct);
        if (session is null || session.HouseholdId.Value != household)
            return Reject(Error.NotFound);
        if (session.Status != ImportStatus.Committed)
            return Reject(Error.Custom("Intake.SessionNotCommitted", "Only committed purchases can be flagged."));
        var line = session.Lines.SingleOrDefault(l => l.Id.Value == lineId);
        if (line is null)
            return Reject(Error.NotFound);
        var result = line.FlagAssociation();
        if (result.IsFailure)
            return Reject(result.Error);
        await sessions.SaveChangesAsync(ct);
        logger.LogInformation("Flagged association for session {SessionId} line {LineId}.", id, lineId);
        return Result.Success();
    }

    private static string CommitRecency(DateTimeOffset? committed, DateOnly purchase, IClock clock)
    {
        if (committed is not { } committedAt)
            return string.Empty;

        var committedDate = clock.ToLocalDate(committedAt);
        var days = committedDate.DayNumber - purchase.DayNumber;
        return days switch
        {
            <= 0 => "committed same day",
            1 => "committed 1 day later",
            _ => $"committed {days} days later",
        };
    }

    public async Task<Result<IntakeSessionView>> LoadAsync(Guid id, CancellationToken ct)
    {
        Result<IntakeSessionView> LoadFailure(Error error)
        {
            logger.LogWarning("Could not load intake session {SessionId} in household {HouseholdId}: {ErrorCode}.",
                id, tenant.HouseholdId, error.Code);
            return error;
        }

        if (tenant.HouseholdId is not { } hid)
            return LoadFailure(Error.Unauthorized);

        var session = await sessions.FindAsync(ImportSessionId.From(id), ct);
        if (session is null || session.HouseholdId.Value != hid)
            return LoadFailure(Error.NotFound);

        Status = session.Status;
        var result = await new GetCommittedSessionDetailQuery(session, tenant).ExecuteAsync(ct);
        if (result.IsFailure)
            return LoadFailure(result.Error);

        Detail = result.Value;
        var currency = await displayCurrency.GetAsync(ct);
        var householdId = HouseholdId.From(hid);

        // Batch-resolve every line's product, stock-existence, and unit code in a fixed number of
        // round-trips regardless of receipt length, then build the grid synchronously from the
        // in-memory lookups (plantry-ubqb — was a sequential 2-3 round-trip-per-line N+1).
        var productIds = Detail.Lines
            .Where(l => !l.IsDismissed)
            .Select(l => l.ProductId ?? l.CreatedProductId)
            .Where(pid => pid.HasValue)
            .Select(pid => pid!.Value)
            .Distinct()
            .ToList();

        var productsById = (await products.ListByIdsAsync(productIds.Select(ProductId.From), ct))
            .ToDictionary(p => p.Id.Value);
        var stockedProductIds = await stocks.ListProductIdsWithStockAsync(householdId, productIds, ct);
        var unitCodesById = (await units.ListAsync(ct)).ToDictionary(u => u.Id.Value, u => u.Code);

        var lines = Detail.Lines
            .Select(line => BuildLineView(line, productsById, stockedProductIds, unitCodesById, currency))
            .ToList();

        var member = (await members.ListMembersAsync(ct)).FirstOrDefault(m => m.UserId == Detail.UserId);
        var purchase = Detail.PurchaseDate ?? clock.ToLocalDate(Detail.CreatedAt);
        return new IntakeSessionView(id, Detail.SourceType.ToString(), Detail.MerchantText, purchase,
            clock.ToLocal(Detail.CreatedAt), CommitRecency(Detail.CommittedAt, purchase, clock),
            member?.DisplayName ?? "someone", currency, MoneyDisplay.Symbol(currency),
            Detail.Lines.Count(l => !l.IsDismissed), Detail.Lines.Where(l => !l.IsDismissed).Sum(l => l.Price ?? 0m),
            Detail.Subtotal, Detail.Tax, Detail.Total, Detail.ReceiptNumber, Detail.PaymentDescriptor, lines);
    }

    private static SessionLineView BuildLineView(
        CommittedLineRow line,
        IReadOnlyDictionary<Guid, Product> productsById,
        IReadOnlySet<Guid> stockedProductIds,
        IReadOnlyDictionary<Guid, string> unitCodesById,
        string currency)
    {
        if (line.IsDismissed)
        {
            return new SessionLineView(
                line.ImportLineId, line.LineNo, line.ReceiptText,
                ProductLabel: "Dismissed during review", ProductId: null, ProductLinkKind: null,
                IsNewProduct: false, HasEachEstimate: false,
                QuantityDisplay: "—",
                PriceDisplay: line.Price is { } p ? MoneyDisplay.Format(p, currency) : "—",
                IsDismissed: true, Price: line.Price);
        }

        var productId = line.ProductId ?? line.CreatedProductId;
        var product = productId is { } pid ? productsById.GetValueOrDefault(pid) : null;
        var productKind = product is null ? null : stockedProductIds.Contains(product.Id.Value) ? "pantry" : "catalog";
        var quantityDisplay = line is { Quantity: { } qty, UnitId: { } unitId }
            ? $"{qty:0.###} {ResolveUnitCode(unitId, unitCodesById)}"
            : "—";

        return new SessionLineView(
            line.ImportLineId, line.LineNo, line.ReceiptText,
            product?.Name ?? "(product removed)", productId, productKind,
            IsNewProduct: line.CreatedProductId.HasValue,
            HasEachEstimate: line.HasEachEstimate,
            QuantityDisplay: quantityDisplay,
            PriceDisplay: line.Price is { } price ? MoneyDisplay.Format(price, currency) : "—",
            IsDismissed: false,
            Quantity: line.Quantity,
            AmendedQuantity: line.AmendedQuantity,
            AmendedQuantityDisplay: line is { AmendedQuantity: { } amended, UnitId: { } uid }
                ? $"{amended:0.###} {ResolveUnitCode(uid, unitCodesById)}" : null,
            AmendedAt: line.AmendedAt,
            Price: line.Price,
            AssociationFlagged: line.AssociationFlagged);
    }

    private static string ResolveUnitCode(Guid unitId, IReadOnlyDictionary<Guid, string> unitCodesById) =>
        unitCodesById.GetValueOrDefault(unitId, "?");
}
