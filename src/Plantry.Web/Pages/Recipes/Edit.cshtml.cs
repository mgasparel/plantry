using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Pages.Shared;
using Plantry.Web.Recipes;

namespace Plantry.Web.Pages.Recipes;

[Authorize]
public sealed class EditModel(RecipeEditorService editor, ICatalogProductReader products) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid? Id { get => editor.Id; set => editor.Id = value; }
    public bool IsCreate => editor.IsCreate;

    [BindProperty]
    public RecipeEditInput Input { get => editor.Input; set => editor.Input = value; }

    public int OriginalServings => editor.OriginalServings;
    public bool HasExistingIngredients => editor.HasExistingIngredients;
    public bool HasPhoto => editor.HasPhoto;
    public IReadOnlyList<SelectListItem> UnitOptions => editor.UnitOptions;
    public IReadOnlyList<SelectListItem> TagOptions => editor.TagOptions;
    public IReadOnlyList<TagCategory> MissingDiversityCategories => editor.MissingDiversityCategories;
    public bool TagSuggestionEligible => editor.TagSuggestionEligible;
    public Guid? ServingUnitId => editor.ServingUnitId;
    public IReadOnlyList<GroupOption> GroupOptions => editor.GroupOptions;
    public IReadOnlyList<SelectListItem> CategoryOptions => editor.CategoryOptions;
    public IReadOnlyList<SelectListItem> LocationOptions => editor.LocationOptions;
    public int IncludedByCount => editor.IncludedByCount;
    public IReadOnlyList<string> IncludedByNames => editor.IncludedByNames;
    public string? SaveError => editor.SaveError;
    public IReadOnlyList<int> ConversionRequiredOrdinals => editor.ConversionRequiredOrdinals;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) =>
        await editor.LoadAsync(ct) ? Page() : NotFound();

    public async Task<IActionResult> OnGetSearchProductsAsync(string q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q))
            return Content("", "text/html");

        var hits = await products.SearchAsync(q.Trim(), ct);

        // Resolve default unit codes in one batch so the pick-product event can carry
        // defaultUnitCode alongside defaultUnit, enabling the in-sheet conversion prompt
        // to display the unit label (e.g. "g") without an extra round-trip.
        var defaultUnitIds = hits.Select(p => p.DefaultUnitId).Distinct().ToList();
        var unitCodes = defaultUnitIds.Count > 0
            ? await products.ResolveUnitCodesAsync(defaultUnitIds, ct)
            : (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();

        // Emit ranked <li> markup. The ranking label (.rk span) mirrors Intake's AlternativesStrip
        // vocabulary (best / N%) for cross-feature consistency per the design (plantry-hl4a §3).
        // The product name is stored in data-name so the click handler can set query = data-name
        // rather than textContent (which would include the .rk label text).
        // The surrounding .ingredient-row catches 'pick-product' and calls selectProduct(row, $event.detail)
        // with access to the current x-for 'row' scope — avoids the nested x-data scope conflict
        // that would occur with a single-arg $el approach.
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

    public async Task<IActionResult> OnGetSearchRecipesAsync(string? q, CancellationToken ct) =>
        new JsonResult(new { hits = await editor.SearchRecipesAsync(q, ct) });

    public async Task<IActionResult> OnGetSuggestTagsAsync(Guid[] productIds, string[] appliedTagNames, CancellationToken ct) =>
        new JsonResult(new { suggestions = await editor.SuggestTagsAsync(productIds, appliedTagNames, ct) });

    public async Task<IActionResult> OnGetCheckConversionAsync(Guid productId, Guid fromUnitId, CancellationToken ct) =>
        ConversionJson(await editor.CheckConversionAsync(productId, null, fromUnitId, ct));

    public async Task<IActionResult> OnGetCheckConversionUnitsAsync(Guid defaultUnitId, Guid fromUnitId, CancellationToken ct) =>
        ConversionJson(await editor.CheckConversionAsync(null, defaultUnitId, fromUnitId, ct));

    // The legacy editor tests for the presence of the missing-unit fields.
    private static JsonResult ConversionJson(RecipeConversionCheck check)
    {
        if (!check.NeedsConversion) return new JsonResult(new { check.NeedsConversion });
        if (check.DefaultUnitMissing || check.RecipeUnitMissing)
            return new JsonResult(new { check.NeedsConversion, check.DefaultUnitMissing, check.RecipeUnitMissing });
        return new JsonResult(new
        {
            check.NeedsConversion, check.DefaultUnitId, check.DefaultUnitCode, check.StockUnits, check.RecipeUnits,
        });
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? photo, CancellationToken ct)
    {
        var saved = await editor.SaveAsync(photo, ModelState.IsValid, ct);
        if (saved is null) return Page();
        var route = new RouteValueDictionary { ["id"] = saved.Id };
        if (saved.DietNudgeEligible) route["dietNudge"] = true;
        if (saved.RippleParentIds.Count > 0) route["rippleParents"] = string.Join(",", saved.RippleParentIds);
        return RedirectToPage("./Details", route);
    }
}
