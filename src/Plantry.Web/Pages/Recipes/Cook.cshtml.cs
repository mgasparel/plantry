using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Recipes.Application;
using Plantry.Web.Recipes;
using Plantry.Web.Pages.Shared;
using Plantry.SharedKernel;

namespace Plantry.Web.Pages.Recipes;

[Authorize]
public sealed class CookModel(CookSessionService session, ICatalogProductReader catalog) : PageModel
{
    private readonly RecipeCookInput _input = new();

    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? Servings { get => _input.Servings; set => _input.Servings = value; }

    [BindProperty(SupportsGet = true)]
    public Guid? PlannedDishId { get => _input.PlannedDishId; set => _input.PlannedDishId = value; }

    [BindProperty(SupportsGet = true)]
    public int? EatingTonight { get => _input.EatingTonight; set => _input.EatingTonight = value; }

    [BindProperty]
    public Guid? PickedYieldProductId { get => _input.PickedYieldProductId; set => _input.PickedYieldProductId = value; }

    [BindProperty]
    public List<Guid> SkippedIngredientIds { get => _input.SkippedIngredientIds; set => _input.SkippedIngredientIds = value; }

    [BindProperty]
    public List<PickerSelectionInput> PickerSelections { get => _input.PickerSelections; set => _input.PickerSelections = value; }

    [BindProperty]
    public Dictionary<Guid, decimal> QuantityOverrides { get => _input.QuantityOverrides; set => _input.QuantityOverrides = value; }

    [BindProperty]
    public List<AddedLineInput> AddedLines { get => _input.AddedLines; set => _input.AddedLines = value; }

    [BindProperty]
    public List<string> SkippedInclusions { get => _input.SkippedInclusions; set => _input.SkippedInclusions = value; }

    [BindProperty]
    public List<string> SkippedInclusionLineKeys { get => _input.SkippedInclusionLineKeys; set => _input.SkippedInclusionLineKeys = value; }

    [BindProperty]
    public Dictionary<string, Guid> InclusionPickerSelections { get => _input.InclusionPickerSelections; set => _input.InclusionPickerSelections = value; }

    [BindProperty]
    public Dictionary<string, decimal> InclusionQuantityOverrides { get => _input.InclusionQuantityOverrides; set => _input.InclusionQuantityOverrides = value; }

    [BindProperty]
    public decimal StoreYieldQuantity { get => _input.StoreYieldQuantity; set => _input.StoreYieldQuantity = value; }

    [BindProperty]
    public DateOnly? StoreYieldExpiry { get => _input.StoreYieldExpiry; set => _input.StoreYieldExpiry = value; }

    public CookViewModel Cook => session.Cook;
    public IReadOnlyList<SelectListItem> UnitOptions => session.UnitOptions;

    public async Task<IActionResult> OnGetSearchProductsAsync(string q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q))
            return Content("", "text/html");

        var hits = await catalog.SearchAsync(q.Trim(), ct);

        var defaultUnitIds = hits.Select(p => p.DefaultUnitId).Distinct().ToList();
        var unitCodes = defaultUnitIds.Count > 0
            ? await catalog.ResolveUnitCodesAsync(defaultUnitIds, ct)
            : (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();

        var html = string.Join("", hits.Select((p, i) =>
        {
            var label = ProductNameMatcher.RankLabel(p.Score, isTopHit: i == 0);
            var unitCode = unitCodes.GetValueOrDefault(p.DefaultUnitId, "");
            return ProductSearchOptionRenderer.RenderPickProductOption(
                p.Id.ToString(), p.Name, label,
                [
                    new ProductOptionField("track", p.TrackStock ? "true" : "false", "track"),
                    new ProductOptionField("default-unit", p.DefaultUnitId.ToString(), "defaultUnit"),
                    new ProductOptionField("default-unit-code", unitCode, "defaultUnitCode"),
                ]);
        }));
        return Content(html, "text/html");
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) =>
        await session.LoadAsync(Id, Servings, EatingTonight, ct) ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return Forbid();
        var outcome = await session.CommitAsync(Id, userId, _input, ct);
        if (outcome is null) return NotFound();
        if (outcome.Error is { } message) return BadRequest(message);
        if (PlannedDishId is null) return RedirectToPage("/Recipes/Details", new { id = Id });
        TempData["ToastMessage"] = $"{outcome.RecipeName} cooked.";
        return RedirectToPage("/MealPlan/Index");
    }
}
