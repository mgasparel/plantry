namespace Plantry.Web.Catalog;

public sealed record SubstitutionListItem(
    Guid Id,
    bool IsIncoming,
    Guid OtherProductId,
    string OtherProductName,
    string PrimaryText,
    string RatioText);

public enum ProductExpiryMode
{
    Default,
    SetDays,
    Never,
    Inherit,
}

public sealed record ExpiryPolicyEditorViewModel(
    string FieldPrefix,
    string Label,
    bool IsVariant,
    ProductExpiryMode Mode,
    int HouseholdDays,
    int? LocalDays,
    bool InheritedNever,
    int? InheritedDays,
    bool EffectiveNever,
    int? EffectiveDays);
