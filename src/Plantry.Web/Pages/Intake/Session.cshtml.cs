using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Plantry.Intake.Application;
using Plantry.Intake.Domain;
using Plantry.SharedKernel;
using Plantry.Web.Intake;

namespace Plantry.Web.Pages.Intake;

[Authorize]
public sealed class SessionModel(IntakeSessionService service) : PageModel
{
    private IntakeSessionView View { get; set; } = null!;
    public CommittedSessionDetail Detail => service.Detail;
    public IReadOnlyList<SessionLineView> Lines => View.Lines;
    public string DisplayCurrency => View.DisplayCurrency;
    public string ScannedByName => View.ScannedByName;
    public bool IsManual => Detail.SourceType == ImportSourceType.Manual;
    public int ItemsAdded => View.ItemsAdded;
    public decimal StockedValue => View.StockedValue;
    public string FormatMoney(decimal amount) => MoneyDisplay.Format(amount, DisplayCurrency);
    public DateOnly ResolvedPurchaseDate => View.ResolvedPurchaseDate;
    public DateTimeOffset ScannedAtLocal => View.ScannedAtLocal;
    public string CommitRecencyText() => View.CommitRecencyText;

    public string? ProductHref(SessionLineView line) => line.ProductLinkKind switch
    {
        "pantry" => Url.Page("/Pantry/Products/Detail", new { id = line.ProductId }),
        "catalog" => Url.Page("/Catalog/Products/Detail", new { id = line.ProductId }),
        _ => null,
    };

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var result = await service.LoadAsync(id, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return Forbid();
            if (result.Error == Error.NotFound)
                return NotFound();
            return service.Status == ImportStatus.Ready
                ? RedirectToPage("/Intake/Review", new { id })
                : RedirectToPage("/Intake/History");
        }

        View = result.Value;
        return Page();
    }
}
