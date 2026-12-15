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
    ISeedConversionPort seedConversion,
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

    public Task<Result<ImportSessionId>> LogAsync(Guid userId, string? merchantText, Guid? selectedStoreId,
        DateOnly purchaseDate, IReadOnlyList<ManualPurchaseLineInput> lines, CancellationToken ct) =>
        new LogManualPurchaseCommand(userId, merchantText, selectedStoreId, purchaseDate, lines,
            sessions, createProduct, addStock, recordPrice, ensureStore, referenceData, seedConversion,
            clock, tenant, transaction, commitLogger, logger).ExecuteAsync(ct);
}
