using Plantry.Pantry.Application;
using Plantry.Pantry.Domain;
using Plantry.Recipes.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.Web.Pages.Catalog.Products;

namespace Plantry.Web.Catalog;

/// <summary>
/// Shared tri-state expiry policy mapping lifted out of <see cref="DetailModel"/> so both the
/// legacy Razor Page and <c>/api/v1/catalog/products/{id}</c> share one source of truth.
/// </summary>
public static class ProductExpiryModeMapper
{
    public sealed record ResolvedExpiryPolicy(
        bool? Never,
        int? Days,
        string? FieldErrorKey = null,
        string? ErrorMessage = null)
    {
        public bool IsValid => ErrorMessage is null;
    }

    public static ProductExpiryMode InitialMode(Product product, bool thawing)
    {
        var never = thawing ? product.NeverExpiresAfterThawing : product.NeverExpiresAfterFreezing;
        var days = thawing ? product.DefaultDueDaysAfterThawing : product.DefaultDueDaysAfterFreezing;

        if (never == true) return ProductExpiryMode.Never;
        if (product.IsVariant && never is null) return ProductExpiryMode.Inherit;
        if (never == false && days is not null) return ProductExpiryMode.SetDays;
        if (days is not null) return ProductExpiryMode.SetDays;
        return ProductExpiryMode.Default;
    }

    public static ExpiryPolicyEditorViewModel BuildExpiryPolicyEditor(
        Product product,
        ExpiryTransitionPolicy inheritedPolicy,
        int householdDays,
        ProductExpiryMode? selectedMode,
        int? localDays,
        bool thawing)
    {
        var mode = selectedMode is { } postedMode
            && Enum.IsDefined(typeof(ProductExpiryMode), postedMode)
            ? postedMode
            : InitialMode(product, thawing);

        var safeLocalDays = localDays is >= 0 and <= 3650 ? localDays : null;
        var effectivePolicy = mode switch
        {
            ProductExpiryMode.Never => new ExpiryTransitionPolicy.Never(),
            ProductExpiryMode.SetDays => new ExpiryTransitionPolicy.Days(safeLocalDays ?? householdDays),
            ProductExpiryMode.Inherit => inheritedPolicy,
            _ => new ExpiryTransitionPolicy.Days(householdDays),
        };

        return new ExpiryPolicyEditorViewModel(
            FieldPrefix: thawing ? "DefaultDueDaysAfterThawing" : "DefaultDueDaysAfterFreezing",
            Label: thawing ? "Expiry after thawing" : "Expiry after freezing",
            IsVariant: product.IsVariant,
            Mode: mode,
            HouseholdDays: householdDays,
            LocalDays: safeLocalDays,
            InheritedNever: inheritedPolicy is ExpiryTransitionPolicy.Never,
            InheritedDays: inheritedPolicy is ExpiryTransitionPolicy.Days inheritedDays ? inheritedDays.Value : null,
            EffectiveNever: effectivePolicy is ExpiryTransitionPolicy.Never,
            EffectiveDays: effectivePolicy is ExpiryTransitionPolicy.Days effectiveDays ? effectiveDays.Value : null);
    }

    public static ResolvedExpiryPolicy ResolvePostedPolicy(
        Product product,
        ProductExpiryMode? mode,
        int? days,
        bool thawing)
    {
        var modeKey = thawing ? "afterThawingMode" : "afterFreezingMode";
        var daysKey = thawing ? "defaultDueDaysAfterThawing" : "defaultDueDaysAfterFreezing";

        if (mode is { } postedMode && !Enum.IsDefined(typeof(ProductExpiryMode), postedMode))
        {
            return new ResolvedExpiryPolicy(
                thawing ? product.NeverExpiresAfterThawing : product.NeverExpiresAfterFreezing,
                days,
                modeKey,
                "Select a valid expiry policy.");
        }

        if (mode is null)
        {
            return new ResolvedExpiryPolicy(
                thawing ? product.NeverExpiresAfterThawing : product.NeverExpiresAfterFreezing,
                days);
        }

        if (mode == ProductExpiryMode.SetDays && days is null)
        {
            return new ResolvedExpiryPolicy(
                false,
                null,
                daysKey,
                "Enter the number of days for a custom expiry policy.");
        }

        if (days is < 0 or > 3650)
        {
            return new ResolvedExpiryPolicy(
                false,
                days,
                daysKey,
                "Days must be between 0 and 3650.");
        }

        if (!product.IsVariant && mode == ProductExpiryMode.Inherit)
        {
            return new ResolvedExpiryPolicy(
                null,
                days,
                modeKey,
                "A root product cannot inherit an expiry policy.");
        }

        return mode switch
        {
            ProductExpiryMode.Never => new ResolvedExpiryPolicy(true, null),
            ProductExpiryMode.SetDays => new ResolvedExpiryPolicy(false, days),
            ProductExpiryMode.Default => new ResolvedExpiryPolicy(product.IsVariant ? false : null, null),
            ProductExpiryMode.Inherit => new ResolvedExpiryPolicy(
                null,
                thawing ? product.DefaultDueDaysAfterThawing : product.DefaultDueDaysAfterFreezing),
            _ => new ResolvedExpiryPolicy(null, days),
        };
    }
}

/// <summary>
/// Best-effort retro-apply of deferred unit-gap consume lines after a product conversion lands or is
/// promoted (plantry-qll2.6). Lifted from <see cref="DetailModel"/> so both Razor and JSON APIs share it.
/// </summary>
public sealed class DeferredUnitGapRunner(
    ApplyDeferredUnitGaps deferredUnitGaps,
    ILogger<DeferredUnitGapRunner> logger)
{
    public async Task TryApplyAsync(Guid productId, CancellationToken ct)
    {
        try
        {
            await deferredUnitGaps.ExecuteAsync([productId], ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Deferred unit-gap retro-apply failed after a conversion landed for product {ProductId}; the next cook of the product self-heals.",
                productId);
        }
    }
}

/// <summary>
/// Builds the display-ready substitution rows touching a catalog product from that product's point of
/// view. Lifted from <see cref="DetailModel"/> so both Razor and JSON APIs share one projection.
/// </summary>
public sealed class ProductSubstitutionViewBuilder(
    ISubstitutionReader substitutionReader,
    IProductRepository products,
    IUnitRepository units)
{
    public async Task<IReadOnlyList<SubstitutionListItem>> ListForProductAsync(
        Guid productId,
        CancellationToken ct)
    {
        var edges = await substitutionReader.ListTouchingProductAsync(productId, ct);
        if (edges.Count == 0)
            return [];

        var otherProductIds = edges
            .Select(e => e.TargetProductId == productId ? e.SubstituteProductId : e.TargetProductId)
            .Distinct()
            .Select(ProductId.From)
            .ToList();
        var otherProducts = await products.ListByIdsAsync(otherProductIds, ct);
        var otherProductNames = otherProducts.ToDictionary(p => p.Id.Value, p => p.Name);

        var unitCodesById = (await units.ListAsync(ct)).ToDictionary(u => u.Id.Value, u => u.Code);
        string UnitCode(Guid unitId) => unitCodesById.GetValueOrDefault(unitId, "?");
        string ProductName(Guid id) => otherProductNames.GetValueOrDefault(id, "(unknown product)");

        return edges
            .Select(edge =>
            {
                var isIncoming = edge.TargetProductId == productId;
                var otherProductId = isIncoming ? edge.SubstituteProductId : edge.TargetProductId;
                var otherName = ProductName(otherProductId);
                var primaryText = isIncoming ? $"Satisfied by {otherName}" : $"Stands in for {otherName}";
                var ratioText = isIncoming
                    ? $"{edge.SubstituteQuantity.ToString("0.######")} {UnitCode(edge.SubstituteUnitId)} of {otherName} ≡ {edge.TargetQuantity.ToString("0.######")} {UnitCode(edge.TargetUnitId)} of this"
                    : $"{edge.SubstituteQuantity.ToString("0.######")} {UnitCode(edge.SubstituteUnitId)} of this ≡ {edge.TargetQuantity.ToString("0.######")} {UnitCode(edge.TargetUnitId)} of {otherName}";
                return new SubstitutionListItem(edge.Id, isIncoming, otherProductId, otherName, primaryText, ratioText);
            })
            .OrderByDescending(s => s.IsIncoming)
            .ThenBy(s => s.OtherProductName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
