using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Market.Application;
using Plantry.Web.Deals;

namespace Plantry.Web.Pages.Deals;

/// <summary>
/// The Deals page (DJ3 / §6a). Delegates board loading, grouping, and stock-up alert add-to-list to
/// <see cref="DealsBoardService"/> so legacy Razor and <c>/api/v1/deals</c> share one implementation.
/// </summary>
[Authorize]
public sealed class IndexModel(DealsBoardService dealsBoard) : PageModel
{
    /// <summary>The route the pending-review "Review" entry deep-links into (the P5-8 queue).</summary>
    public const string ReviewQueueUrl = "/Deals/Review";

    /// <summary>Household display currency (plantry-2x6e.2) — deal prices + stock-up alerts render through MoneyDisplay with it.</summary>
    public string DisplayCurrency { get; private set; } = "USD";

    public DealsBoard Board { get; private set; } = new([], []);

    /// <summary>Stock-up alerts (P5-10 / DJ5): frequently-bought products that currently have an active deal.</summary>
    public IReadOnlyList<StockUpAlert> Alerts { get; private set; } = [];

    /// <summary>Active deals grouped by store name (A→Z) for the "By store" segment.</summary>
    public IReadOnlyList<DealGroup> GroupedByStore { get; private set; } = [];

    /// <summary>Active deals grouped by product category ("Uncategorized" last) for the "By category" segment.</summary>
    public IReadOnlyList<DealGroup> GroupedByCategory { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var data = await dealsBoard.GetBoardAsync(ct);
        Board = data.Board;
        DisplayCurrency = data.DisplayCurrency;
        Alerts = data.Alerts;
        GroupedByStore = data.GroupedByStore;
        GroupedByCategory = data.GroupedByCategory;
    }

    public async Task<IActionResult> OnPostAddToListAsync(Guid productId, Guid dealId, CancellationToken ct = default)
    {
        var ok = await dealsBoard.AddAlertToShoppingAsync(productId, dealId, ct);
        return ok ? new OkResult() : BadRequest();
    }
}

/// <summary>A labelled group of active deals — one store or one category — for the grouping toggle.</summary>
public sealed record DealGroup(string Label, IReadOnlyList<DealView> Deals);
