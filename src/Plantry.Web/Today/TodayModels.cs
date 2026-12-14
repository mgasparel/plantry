using Plantry.Planning.Domain;

namespace Plantry.Web.Today;

public sealed record ReviewBannerItem(
    string Kind,
    string SessionId,
    string Title,
    string Sub,
    string ActionUrl,
    DateTimeOffset CreatedAt);

public sealed record PlannedMealDishVm(string Name, DishKind Kind, int Servings, string? UnitCode = null, decimal? Quantity = null);

public sealed record PlannedMealSlotVm(
    MealSlotId SlotId,
    string SlotLabel,
    bool IsPlanned,
    Guid? RecipeId,
    string? RecipeName,
    bool HasPhoto,
    IReadOnlyList<PlannedMealDishVm> Dishes,
    string? Note,
    int? CookTimeMinutes,
    IReadOnlyList<Guid> EffectiveAttendees,
    bool IsFullyCookable,
    Guid MealId,
    bool HasExpiringIngredients,
    bool IsCooked);
