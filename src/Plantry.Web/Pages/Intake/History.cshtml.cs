using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Web.Intake;

namespace Plantry.Web.Pages.Intake;

[Authorize]
public sealed class HistoryModel(IntakeHistoryService service) : PageModel
{
    public string DisplayCurrency { get; private set; } = "USD";
    public IReadOnlyList<IntakeMonthBlock> MonthBlocks { get; private set; } = [];

    /// <summary>Unix-ms cursor for the next "Show earlier" fetch; null when this page reached the end.</summary>
    public long? NextCursor { get; private set; }

    public Task OnGetAsync(CancellationToken ct) => LoadAsync(null, ct);

    public async Task<IActionResult> OnGetMoreAsync(long before, CancellationToken ct)
    {
        await LoadAsync(DateTimeOffset.FromUnixTimeMilliseconds(before), ct);
        return Partial("_HistoryBlocks", this);
    }

    private async Task LoadAsync(DateTimeOffset? before, CancellationToken ct)
    {
        var page = await service.ListAsync(before, GetIntakeHistoryQuery.DefaultPageSize, ct);
        DisplayCurrency = page.DisplayCurrency;
        MonthBlocks = page.Blocks;
        NextCursor = page.NextCursor;
    }

    public static string FormatDate(DateOnly date) => date.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    public string FormatAmount(decimal amount) => MoneyDisplay.Format(amount, DisplayCurrency);
}
