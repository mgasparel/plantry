using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Pantry.Application;
using Plantry.Web.Pantry;

namespace Plantry.Web.Pages.Pantry.TakeStock;

[Authorize]
public sealed class IndexModel(TakeStockService takeStock) : PageModel
{
    public IReadOnlyList<TakeStockLocationRow> Locations { get; private set; } = [];
    public bool HasNoLocationProducts { get; private set; }
    public DateTimeOffset NowUtc { get; private set; }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var data = await takeStock.GetLocationsAsync(ct);
        NowUtc = data.NowUtc;
        Locations = data.Locations;
        HasNoLocationProducts = data.NoLocationCount > 0;
    }

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct = default)
    {
        await OnGetAsync(ct);
        return Partial("_LocationList", this);
    }
}
