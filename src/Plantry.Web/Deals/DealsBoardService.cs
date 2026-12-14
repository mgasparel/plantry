using Plantry.Market.Services;
using Plantry.Identity.Services;
using Plantry.Market.Application;
using Plantry.Market.Domain;

namespace Plantry.Web.Deals;

public sealed record DealsBoardData(
    DealsBoard Board,
    string DisplayCurrency,
    IReadOnlyList<StockUpAlert> Alerts,
    IReadOnlyList<DealGroup> GroupedByStore,
    IReadOnlyList<DealGroup> GroupedByCategory);

/// <summary>
/// Shared Web-layer Deals browse facade backing both <c>Pages/Deals/Index</c>
/// and <c>/api/v1/deals/*</c> Minimal APIs.
/// </summary>
public sealed class DealsBoardService(
    BrowseDeals browseDeals,
    StockUpAlerts stockUpAlerts,
    DisplayCurrencyAccessor displayCurrency,
    DealShoppingListWriter shoppingWriter)
{
    public async Task<DealsBoardData> GetBoardAsync(CancellationToken ct = default)
    {
        var board = await browseDeals.BrowseAsync(ct);
        var currency = await displayCurrency.GetAsync(ct);
        var alerts = await stockUpAlerts.ComputeAsync(board.Active, ct);

        var groupedByStore = board.Active
            .GroupBy(d => d.StoreName)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DealGroup(g.Key, g.ToList()))
            .ToList();

        var groupedByCategory = board.Active
            .GroupBy(d => d.CategoryLabel)
            .OrderBy(g => g.Key == "Uncategorized" ? 1 : 0)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DealGroup(g.Key, g.ToList()))
            .ToList();

        return new DealsBoardData(board, currency, alerts, groupedByStore, groupedByCategory);
    }

    public async Task<bool> AddAlertToShoppingAsync(Guid productId, Guid dealId, CancellationToken ct = default)
    {
        if (productId == Guid.Empty || dealId == Guid.Empty)
            return false;

        await shoppingWriter.AddItemAsync(productId, DealId.From(dealId), ct);
        return true;
    }
}

public sealed record DealGroup(string Label, IReadOnlyList<DealView> Deals);
