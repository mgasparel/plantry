using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.Web.Pages.Shared;
using Plantry.Web.Pantry;

namespace Plantry.Web.Pages.Pantry.TakeStock;

[Authorize]
public sealed class WalkModel(TakeStockService takeStock) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid LocationId { get; set; }

    public string? LocationName { get; private set; }
    public string CountedAgoText { get; private set; } = "Never counted";
    public IReadOnlyList<TakeStockLocationProductRow> Rows { get; private set; } = [];
    public string IslandRowsJson { get; private set; } = "[]";
    public IReadOnlyList<SelectListItem> UnitOptions { get; private set; } = [];
    public IReadOnlyList<GroupOption> GroupOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> CategoryOptions { get; private set; } = [];
    public IReadOnlyList<SelectListItem> LocationOptions { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct = default) =>
        await LoadAsync(ct);

    public async Task<IActionResult> OnGetSearchProductsAsync(string q, CancellationToken ct)
    {
        var hits = await takeStock.SearchProductsAsync(q, ct);
        if (hits.Count == 0)
            return Content("", "text/html");

        var html = string.Join("", hits.Select((p, i) =>
        {
            var label = ProductNameMatcher.RankLabel(p.Score, isTopHit: i == 0);
            return ProductSearchOptionRenderer.RenderPickProductOption(
                p.ProductId.ToString(), p.Name, label,
                [
                    new ProductOptionField("track", "true", "track", "'true'"),
                    new ProductOptionField("default-location", p.DefaultLocationId.ToString()),
                    new ProductOptionField("default-unit", p.DefaultUnitId.ToString(), "defaultUnitId"),
                ]);
        }));
        return Content(html, "text/html");
    }

    public async Task<IActionResult> OnPostAddItemAsync(CancellationToken ct = default)
    {
        using var bodyReader = new StreamReader(Request.Body);
        var bodyJson = await bodyReader.ReadToEndAsync(ct);
        AddItemRequest? payload;
        try
        {
            payload = JsonSerializer.Deserialize<AddItemRequest>(bodyJson, JsonOptions);
        }
        catch
        {
            return BadRequest(new { error = "Invalid request body." });
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.Name))
            return BadRequest(new { error = "Name is required." });

        var outcome = await takeStock.AddItemAsync(
            LocationId,
            new TakeStockAddItemInput(
                payload.Name,
                payload.DefaultUnitId,
                payload.CountedValue,
                payload.CountedUnitId == Guid.Empty ? null : payload.CountedUnitId,
                payload.NewGroupId,
                payload.NewGroupName,
                payload.CategoryId,
                payload.DefaultLocationId,
                payload.ExpiryDate,
                payload.ConversionFactor),
            CurrentUserId,
            ct);

        if (outcome.ErrorCode == Error.Unauthorized.Code)
            return Unauthorized();

        if (!outcome.IsSuccess)
        {
            if (outcome.NeedsConversion)
            {
                return new JsonResult(new
                {
                    isSuccess = false,
                    needsConversion = true,
                    fromUnitId = outcome.FromUnitId,
                    fromUnitCode = outcome.FromUnitCode,
                    toUnitId = outcome.ToUnitId,
                    toUnitCode = outcome.ToUnitCode,
                    error = outcome.Error,
                });
            }

            return new JsonResult(new { isSuccess = false, error = outcome.Error });
        }

        return new JsonResult(new
        {
            isSuccess = true,
            productId = outcome.ProductId,
            productName = outcome.ProductName,
            unitCode = outcome.UnitCode,
            unitId = outcome.UnitId,
            countedValue = outcome.CountedValue,
        });
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct = default)
    {
        using var bodyReader = new StreamReader(Request.Body);
        var bodyJson = await bodyReader.ReadToEndAsync(ct);
        SaveRequest? payload;
        try
        {
            payload = JsonSerializer.Deserialize<SaveRequest>(bodyJson, JsonOptions);
        }
        catch
        {
            return BadRequest(new { error = "Invalid request body." });
        }

        if (payload?.Items is null)
            return BadRequest(new { error = "No items supplied." });

        var result = await takeStock.SaveCountsAsync(
            LocationId,
            payload.Items
                .Select(i => new TakeStockCountInput(i.ProductId, i.CountedValue, i.CountedUnitId, i.Reason, i.ExpiryDate))
                .ToList(),
            CurrentUserId,
            ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return Unauthorized();
            return StatusCode(500, new { error = result.Error.Description });
        }

        var perRowResults = result.Value.Results.Select(r => r.NeedsConversion
            ? (object)new
            {
                r.ProductId,
                r.IsSuccess,
                needsConversion = true,
                fromUnitId = r.FromUnitId,
                fromUnitCode = r.FromUnitCode,
                toUnitId = r.ToUnitId,
                toUnitCode = r.ToUnitCode,
                error = r.Error,
            }
            : new
            {
                r.ProductId,
                r.IsSuccess,
                error = r.Error,
            });

        return new JsonResult(new { results = perRowResults, countedAgo = result.Value.CountedAgo });
    }

    public async Task<IActionResult> OnPostCompleteAsync(CancellationToken ct = default)
    {
        var result = await takeStock.CompleteLocationAsync(LocationId, ct);
        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return Unauthorized();
            return StatusCode(500, new { error = result.Error.Description });
        }

        return new JsonResult(new { isSuccess = true, countedAgo = result.Value });
    }

    public async Task<IActionResult> OnPostAddConversionAsync(CancellationToken ct = default)
    {
        using var bodyReader = new StreamReader(Request.Body);
        var bodyJson = await bodyReader.ReadToEndAsync(ct);
        AddConversionRequest? payload;
        try
        {
            payload = JsonSerializer.Deserialize<AddConversionRequest>(bodyJson, JsonOptions);
        }
        catch
        {
            return BadRequest(new { error = "Invalid request body." });
        }

        if (payload is null
            || payload.ProductId == Guid.Empty
            || payload.FromUnitId == Guid.Empty
            || payload.ToUnitId == Guid.Empty)
            return BadRequest(new { error = "productId, fromUnitId, and toUnitId are required." });

        var result = await takeStock.AddConversionAsync(
            LocationId, payload.ProductId, payload.FromUnitId, payload.ToUnitId, payload.Factor, ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return Unauthorized();
            return new JsonResult(new { isSuccess = false, error = result.Error.Description });
        }

        return new JsonResult(new { isSuccess = true });
    }

    public async Task<IActionResult> OnGetLotsAsync(Guid productId, CancellationToken ct = default)
    {
        var lots = await takeStock.ListLotsAsync(productId, LocationId, ct);
        return Partial("_LotPanel", new LotPanelModel(productId, LocationId, lots));
    }

    public async Task<IActionResult> OnPostSaveLotsAsync(Guid productId, CancellationToken ct = default)
    {
        using var bodyReader = new StreamReader(Request.Body);
        var bodyJson = await bodyReader.ReadToEndAsync(ct);
        SaveLotsRequest? payload;
        try
        {
            payload = JsonSerializer.Deserialize<SaveLotsRequest>(bodyJson, JsonOptions);
        }
        catch
        {
            return BadRequest(new { error = "Invalid request body." });
        }

        if (payload?.Adjustments is null)
            return BadRequest(new { error = "No adjustments supplied." });

        var result = await takeStock.SaveLotsAsync(
            LocationId,
            productId,
            payload.Adjustments
                .Select(a => new TakeStockLotAdjustmentInput(a.EntryId, a.Amount, a.UnitId, a.Reason, a.ExpiryDate, a.SetExpiry))
                .ToList(),
            CurrentUserId,
            ct);

        if (result.IsFailure)
        {
            if (result.Error == Error.Unauthorized)
                return Unauthorized();
            return StatusCode(500, new { error = result.Error.Description });
        }

        var responseItems = result.Value.Results.Select(r => new
        {
            r.EntryId,
            r.IsSuccess,
            error = r.Error,
        });

        return new JsonResult(new { results = responseItems, countedAgo = result.Value.CountedAgo });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var data = await takeStock.GetWalkAsync(LocationId, ct);
        LocationName = data.LocationName;
        CountedAgoText = data.CountedAgoText;
        Rows = data.Rows;
        IslandRowsJson = BuildIslandRowsJson(Rows);

        UnitOptions = UnitSelectListBuilder.BuildFromUnits(
            data.Units,
            u => u.Id.Value.ToString(),
            u => u.Code);

        GroupOptions = data.Groups
            .Select(p => new GroupOption(p.Id.Value.ToString(), p.Name))
            .ToList();

        CategoryOptions = data.Categories
            .Select(c => new SelectListItem(c.Name, c.Id.Value.ToString()))
            .ToList();

        LocationOptions = data.Locations
            .Select(l => new SelectListItem(l.LocationName, l.LocationId.ToString()))
            .ToList();
    }

    private string BuildIslandRowsJson(IReadOnlyList<TakeStockLocationProductRow> rows)
    {
        var list = rows.Select(r => new IslandRowVm(
            r.ProductId,
            r.ProductName,
            r.RecordedQuantity,
            r.DisplayUnitCode,
            r.DisplayUnitId,
            r.HasActiveStock,
            Url.Page("./Walk", "Lots", new { locationId = LocationId, productId = r.ProductId }) ?? "",
            r.SupportedUnits?
                .Select(u => new UnitOptionVm(u.UnitId, u.Code))
                .ToList() ?? [],
            Url.Page("./Walk", "SaveLots", new { locationId = LocationId, productId = r.ProductId }) ?? "",
            r.CategoryName,
            r.CategorySortOrder));

        return JsonSerializer.Serialize(list, TakeStockHydrationJson.Options);
    }

    private Guid CurrentUserId =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed class SaveRequest
    {
        public List<SaveItem>? Items { get; set; }
    }

    private sealed class SaveItem
    {
        public Guid ProductId { get; set; }
        public decimal CountedValue { get; set; }
        public string? CountedUnitId { get; set; }
        public string? Reason { get; set; }
        public DateOnly? ExpiryDate { get; set; }
    }

    private sealed class SaveLotsRequest
    {
        public List<SaveLotAdjust>? Adjustments { get; set; }
    }

    private sealed class AddConversionRequest
    {
        public Guid ProductId { get; set; }
        public Guid FromUnitId { get; set; }
        public Guid ToUnitId { get; set; }
        public decimal Factor { get; set; }
    }

    private sealed class SaveLotAdjust
    {
        public Guid? EntryId { get; set; }
        public decimal Amount { get; set; }
        public Guid UnitId { get; set; }
        public string? Reason { get; set; }
        public DateOnly? ExpiryDate { get; set; }
        public bool SetExpiry { get; set; }
    }

    private sealed class AddItemRequest
    {
        public string? Name { get; set; }
        public Guid DefaultUnitId { get; set; }
        public decimal CountedValue { get; set; }
        public Guid CountedUnitId { get; set; }
        public string? NewGroupId { get; set; }
        public string? NewGroupName { get; set; }
        public Guid? CategoryId { get; set; }
        public Guid? DefaultLocationId { get; set; }
        public DateOnly? ExpiryDate { get; set; }
        public decimal? ConversionFactor { get; set; }
    }
}

public sealed record LotPanelModel(
    Guid ProductId,
    Guid LocationId,
    IReadOnlyList<TakeStockLotRow> Lots);
