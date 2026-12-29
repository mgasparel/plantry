using Plantry.Identity.Services;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Intake;

public sealed record ManualIntakeOptions(DateOnly Today, string CurrencySymbol, IntakeOptions Reference);

public sealed class IntakeManualService(
    IImportSessionRepository sessions,
    IReviewReferenceDataProvider referenceData,
    ICreateProductPort createProduct,
    IAddStockPort addStock,
    IRecordPricePort recordPrice,
    IEnsurePurchaseStorePort ensureStore,
    IClock clock,
    ITenantContext tenant,
    DisplayCurrencyAccessor displayCurrency,
    ICommandTransaction transaction,
    ILogger<CommitSessionCommand> commitLogger,
    ILogger<LogManualPurchaseCommand> logger)
{
    public DateOnly Today => clock.ToLocalDate(clock.UtcNow);

    public Task<ReviewReferenceData> GetReferenceAsync(CancellationToken ct) => referenceData.GetAsync(ct);

    public async Task<string> GetCurrencySymbolAsync(CancellationToken ct) =>
        MoneyDisplay.Symbol(await displayCurrency.GetAsync(ct));

    public async Task<ManualIntakeOptions> GetOptionsAsync(CancellationToken ct)
    {
        var today = Today;
        return new ManualIntakeOptions(today, await GetCurrencySymbolAsync(ct),
            IntakeReviewHydrationBuilder.BuildOptions(await GetReferenceAsync(ct), today));
    }

    public bool HasSavedReview { get; private set; }

    public async Task<Result<ImportSessionId>> LogAsync(ImportSessionId sessionId, Guid userId, string? merchantText, Guid? selectedStoreId,
        DateOnly purchaseDate, IReadOnlyList<ManualPurchaseLineInput> lines, CancellationToken ct)
    {
        var command = new LogManualPurchaseCommand(sessionId, userId, merchantText, selectedStoreId, purchaseDate, lines,
            sessions, createProduct, addStock, recordPrice, ensureStore, referenceData,
            clock, tenant, transaction, commitLogger, logger);
        var result = await command.ExecuteAsync(ct);
        HasSavedReview = command.HasSavedReview;
        return result;
    }
}
