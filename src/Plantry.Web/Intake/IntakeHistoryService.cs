using Plantry.Identity.Services;
using System.Globalization;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Web.Intake;

public sealed record IntakeMonthBlock(string Label, IReadOnlyList<IntakeHistoryRow> Rows);
public sealed record IntakeHistoryData(string DisplayCurrency, IReadOnlyList<IntakeMonthBlock> Blocks, long? NextCursor);
public sealed record IntakeSummary(CommittedSessionSummary Summary, string DisplayCurrency)
{
    public string CurrencySymbol => MoneyDisplay.Symbol(DisplayCurrency);
}

public sealed class IntakeHistoryService(
    IImportSessionRepository sessions,
    ITenantContext tenant,
    DisplayCurrencyAccessor displayCurrency,
    IClock clock,
    ILogger<IntakeHistoryService> logger)
{
    public async Task<Result<IntakeSummary>> SummaryAsync(Guid id, CancellationToken ct)
    {
        var result = await new GetCommittedSessionSummaryQuery(
            ImportSessionId.From(id), sessions, tenant).ExecuteAsync(ct);
        if (result.IsFailure)
        {
            logger.LogWarning("Could not load intake summary for session {SessionId} in household {HouseholdId}: {ErrorCode}.",
                id, tenant.HouseholdId, result.Error.Code);
            return result.Error;
        }

        return new IntakeSummary(result.Value, await displayCurrency.GetAsync(ct));
    }

    public async Task<IntakeHistoryData> ListAsync(DateTimeOffset? before, int take, CancellationToken ct)
    {
        var currency = await displayCurrency.GetAsync(ct);
        if (tenant.HouseholdId is not { } hid)
        {
            logger.LogWarning("Could not load intake history without a household: {ErrorCode}.", Error.Unauthorized.Code);
            return new IntakeHistoryData(currency, [], null);
        }

        var page = await new GetIntakeHistoryQuery(sessions, clock)
            .ExecuteAsync(HouseholdId.From(hid), before, take, ct);
        var blocks = page.Rows
            .GroupBy(r => new DateOnly(r.Date.Year, r.Date.Month, 1))
            .OrderByDescending(g => g.Key)
            .Select(g => new IntakeMonthBlock(g.Key.ToString("MMMM yyyy", CultureInfo.InvariantCulture), g.ToList()))
            .ToList();
        return new IntakeHistoryData(currency, blocks, page.NextCursor?.ToUnixTimeMilliseconds());
    }
}
