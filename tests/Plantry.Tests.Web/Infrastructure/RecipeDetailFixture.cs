using Plantry.Recipes.Application;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using RecipesDomain = Plantry.Recipes.Domain;
using ProductStock = Plantry.Recipes.Application.ProductStock;

namespace Plantry.Tests.Web.Infrastructure;

/// <summary>
/// Builds a deterministic <see cref="Recipe"/> for L4 snapshot tests of the Detail page.
/// The recipe exercises all render paths: a photo (present so the image link renders), meta
/// (servings, cook time, source), tag pills, an ingredient list with group headings and an
/// untracked staple (C12), and multi-paragraph directions with a section heading (C13).
/// </summary>
public static class RecipeDetailFixture
{
    public static readonly Guid HouseholdAId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    // Fixed recipe id (scrubbed to Guid_N in snapshots).
    public static readonly RecipeId RecipeId = RecipesDomain.RecipeId.From(
        Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"));

    // Product ids.
    public static readonly Guid TomatoId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid GarlicId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid PastaId  = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid SaltId   = Guid.Parse("44444444-4444-4444-4444-444444444444"); // untracked

    public static readonly Guid EachUnitId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid GramUnitId = Guid.Parse("66666666-6666-6666-6666-666666666666");

    // Fraction-styled unit (plantry-95w5), used only by BuildWithFractionStyledUnit()'s own recipe —
    // isolated from the base fixture recipe above so it never perturbs the other snapshots.
    public static readonly Guid CupUnitId = Guid.Parse("99999999-0000-0000-0000-000000000001");

    // Home-produced product (plantry-4osq), used only by BuildWithProducedIngredient()'s own recipe —
    // isolated from the base fixture recipe above so it never perturbs the other snapshots.
    public static readonly Guid GardenTomatoesId = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");

    // Tag ids.
    public static readonly TagId VegetarianTagId = new(Guid.Parse("77777777-7777-7777-7777-777777777777"));
    public static readonly TagId SpicyTagId      = new(Guid.Parse("88888888-8888-8888-8888-888888888888"));

    /// <summary>
    /// Builds the representative recipe via the domain API. Photo is set to a minimal JPEG
    /// stub so <see cref="Recipe.Photo"/> is non-null (the Detail page renders an img tag).
    /// </summary>
    public static Recipe Build()
    {
        var hid = HouseholdId.From(HouseholdAId);
        var clock = SystemClock.Instance;

        var recipe = Recipe.Create(hid, "Tomato Pasta", defaultServings: 4, clock).Value;

        recipe.SetCookTime(30, clock);
        recipe.SetSource("Nonna's recipe book", clock);
        recipe.SetDirections(
            "Bring a large pot of salted water to the boil.\n\n" +
            "Cook pasta according to package directions until al dente.\n\n" +
            "# For the sauce\n\n" +
            "Heat olive oil in a pan over medium heat.\n\n" +
            "Add garlic and cook until fragrant. Add tomatoes and simmer for 15 minutes.\n\n" +
            "Drain pasta and toss with sauce. Season to taste.",
            clock);

        recipe.SetTags([VegetarianTagId, SpicyTagId], clock);

        recipe.ReplaceIngredients(
        [
            new IngredientLine(PastaId,  400m, GramUnitId, GroupHeading: "Pasta",  Ordinal: 1),
            new IngredientLine(TomatoId, 500m, GramUnitId, GroupHeading: "Sauce",  Ordinal: 2),
            new IngredientLine(GarlicId, 3m,   EachUnitId, GroupHeading: "Sauce",  Ordinal: 3),
            // Untracked staple: no qty/unit (C12 — "to taste")
            new IngredientLine(SaltId, Quantity: null, UnitId: null, GroupHeading: "Sauce", Ordinal: 4),
        ], clock);

        // Minimal JPEG stub so HasPhoto=true and the hero img link renders.
        recipe.SetPhoto([0xFF, 0xD8, 0xFF, 0xE0], "image/jpeg", sha256: null, clock);

        return recipe;
    }

    /// <summary>
    /// Builds a variant of the fixture recipe where EVERY ingredient is untracked / "to taste"
    /// (null Quantity/UnitId) — the all-untracked shape (plantry-7vb7). <see cref="CostingService"/>
    /// excludes every line from <c>CostableCount</c> (C12), so this recipe always costs to
    /// <c>CostCompleteness.None</c> with <c>CostableCount == 0</c> and an empty
    /// <c>MissingPriceProductIds</c> — there is nothing to name because nothing is costable, as
    /// distinct from the "costable but unpriced" None shape <see cref="Build"/> + <see cref="PricesNone"/>
    /// exercises.
    /// </summary>
    public static Recipe BuildAllUntracked()
    {
        var hid = HouseholdId.From(HouseholdAId);
        var clock = SystemClock.Instance;

        var recipe = Recipe.Create(hid, "Herb Garnish", defaultServings: 4, clock).Value;

        recipe.SetDirections("Sprinkle to taste.", clock);

        recipe.ReplaceIngredients(
        [
            new IngredientLine(PastaId,  Quantity: null, UnitId: null, GroupHeading: "Garnish", Ordinal: 1),
            new IngredientLine(TomatoId, Quantity: null, UnitId: null, GroupHeading: "Garnish", Ordinal: 2),
            new IngredientLine(SaltId,   Quantity: null, UnitId: null, GroupHeading: "Garnish", Ordinal: 3),
        ], clock);

        return recipe;
    }

    /// <summary>
    /// Builds a recipe with a single untracked ingredient (Salt, <c>TrackStock: false</c>) that HAS a
    /// real authored quantity/unit (2 ea) — plantry-cbww's repro. Untracked-ness (Product.TrackStock)
    /// is orthogonal to whether a quantity was supplied (R5); this is distinct from
    /// <see cref="BuildAllUntracked"/>, whose untracked lines are all null-qty ("to taste").
    /// </summary>
    public static Recipe BuildWithUntrackedQuantity()
    {
        var hid = HouseholdId.From(HouseholdAId);
        var clock = SystemClock.Instance;

        var recipe = Recipe.Create(hid, "Untracked With Quantity", defaultServings: 4, clock).Value;
        recipe.ReplaceIngredients(
        [
            new IngredientLine(SaltId, 2m, EachUnitId, GroupHeading: null, Ordinal: 1),
        ], clock);

        return recipe;
    }

    /// <summary>
    /// Builds a recipe with a single ¼-cup ingredient in a <c>DisplayStyle.Fraction</c>-styled unit
    /// (plantry-95w5's repro: "Nutritional Yeast" at ¼ cup, 4 default servings) — proves the
    /// fraction-style flag threads from the catalog reader onto the rendered client-side scaler call
    /// (<c>fmt(qty, 'fraction')</c>), the wiring the bug's decimal-only JS twin was missing.
    /// </summary>
    public static Recipe BuildWithFractionStyledUnit()
    {
        var hid = HouseholdId.From(HouseholdAId);
        var clock = SystemClock.Instance;

        var recipe = Recipe.Create(hid, "Fraction Style Recipe", defaultServings: 4, clock).Value;
        recipe.ReplaceIngredients(
        [
            new IngredientLine(PastaId, 0.25m, CupUnitId, GroupHeading: null, Ordinal: 1),
        ], clock);

        return recipe;
    }

    /// <summary>Unit codes for <see cref="BuildWithFractionStyledUnit"/>'s recipe (adds "cup" to the base set).</summary>
    public static IReadOnlyDictionary<Guid, string> UnitCodesWithCup() =>
        new Dictionary<Guid, string>(UnitCodes()) { [CupUnitId] = "cup" };

    /// <summary>
    /// Recipe for the home-produced exclusion scenario (plantry-4osq): one ordinary tracked ingredient
    /// (Pasta) and one tracked HOME-PRODUCED ingredient (Garden Tomatoes) — both quantity-bearing, both
    /// zero-stock so BOTH would classify Missing at the fulfillment layer. Proves "Add missing" and
    /// "Add all ingredients" count only the purchasable (non-produced) one — a future regression that
    /// re-introduces the produced product into either button's target set would flip PendingLines from
    /// 1 to 2 here. <see cref="RecipeDetailProducedExclusionFactory"/> marks GardenTomatoesId produced
    /// via the FakeCatalogProductReader's <c>produced</c> set — the domain <see cref="CatalogProduct"/>
    /// record deliberately carries no IsProduced field (see ICatalogProductReader.cs's root-cause note).
    /// </summary>
    public static Recipe BuildWithProducedIngredient()
    {
        var hid = HouseholdId.From(HouseholdAId);
        var clock = SystemClock.Instance;

        var recipe = Recipe.Create(hid, "Garden Pasta", defaultServings: 2, clock).Value;
        recipe.ReplaceIngredients(
        [
            new IngredientLine(PastaId, 200m, GramUnitId, GroupHeading: null, Ordinal: 1),
            new IngredientLine(GardenTomatoesId, 3m, EachUnitId, GroupHeading: null, Ordinal: 2),
        ], clock);

        return recipe;
    }

    /// <summary>Product set for <see cref="BuildWithProducedIngredient"/> — adds Garden Tomatoes
    /// (stock-tracked) to the base four-product set.</summary>
    public static IReadOnlyDictionary<Guid, CatalogProduct> ProductsWithGardenTomatoes() =>
        new Dictionary<Guid, CatalogProduct>(Products())
        {
            [GardenTomatoesId] = new(GardenTomatoesId, "Garden Tomatoes", TrackStock: true, EachUnitId, null, false, []),
        };

    /// <summary>Per-unit fraction/decimal display style — only "cup" is Fraction-styled (plantry-95w5).</summary>
    public static IReadOnlyDictionary<Guid, bool> UnitDisplayStyles() =>
        new Dictionary<Guid, bool> { [CupUnitId] = true };

    /// <summary>Products the page resolves ingredient names from.</summary>
    public static IReadOnlyDictionary<Guid, CatalogProduct> Products() =>
        new Dictionary<Guid, CatalogProduct>
        {
            [PastaId]  = new(PastaId,  "Rigatoni",       TrackStock: true,  GramUnitId, null, false, []),
            [TomatoId] = new(TomatoId, "Canned Tomatoes", TrackStock: true, GramUnitId, null, false, []),
            [GarlicId] = new(GarlicId, "Garlic Cloves",   TrackStock: true, EachUnitId, null, false, []),
            [SaltId]   = new(SaltId,   "Salt",            TrackStock: false, EachUnitId, null, false, []),
        };

    /// <summary>Unit codes the page resolves ingredient quantities against.</summary>
    public static IReadOnlyDictionary<Guid, string> UnitCodes() =>
        new Dictionary<Guid, string>
        {
            [GramUnitId] = "g",
            [EachUnitId] = "ea",
        };

    /// <summary>Tag names the page resolves tag pills from.</summary>
    public static IReadOnlyDictionary<TagId, string> TagNames() =>
        new Dictionary<TagId, string>
        {
            [VegetarianTagId] = "Vegetarian",
            [SpicyTagId]      = "Spicy",
        };

    /// <summary>
    /// Stock snapshots for the fixture recipe's tracked ingredients.
    /// Pasta (Rigatoni): 600g available — InStock (need 400g).
    /// Tomatoes: 200g available — Low (need 500g).
    /// Garlic: 0 — Missing; expiry set to today+2 for Use-soon flag.
    /// Salt: untracked — no stock record needed.
    /// </summary>
    public static IReadOnlyDictionary<Guid, ProductStock> Stock(DateOnly today) =>
        new Dictionary<Guid, ProductStock>
        {
            [PastaId]  = new(PastaId,  600m, GramUnitId, SoonestExpiry: null),
            [TomatoId] = new(TomatoId, 200m, GramUnitId, SoonestExpiry: null),
            // Garlic: no stock record (Missing). Expiry on a non-zero lot wouldn't apply here
            // because the product has 0 stock. We omit it so FulfillmentService returns Missing.
            // (We add Garlic to the expiry scenario via GarlicExpiryStock below.)
        };

    /// <summary>
    /// Stock snapshots for the "expiry" scenario: Garlic has 5 cloves but expires in 2 days
    /// (Use-soon flag). Pasta and Tomatoes same as normal fixture.
    /// </summary>
    public static IReadOnlyDictionary<Guid, ProductStock> StockWithExpiry(DateOnly today) =>
        new Dictionary<Guid, ProductStock>
        {
            [PastaId]  = new(PastaId,  600m, GramUnitId, SoonestExpiry: null),
            [TomatoId] = new(TomatoId, 600m, GramUnitId, SoonestExpiry: null),
            [GarlicId] = new(GarlicId, 5m,   EachUnitId, SoonestExpiry: today.AddDays(2)),
        };

    /// <summary>
    /// Stock snapshots for the "expired" scenario (plantry-17n): Garlic has 5 cloves but
    /// expired 3 days ago (negative ExpiresWithinDays). Pasta and Tomatoes InStock, no expiry.
    /// </summary>
    public static IReadOnlyDictionary<Guid, ProductStock> StockWithExpiredLot(DateOnly today) =>
        new Dictionary<Guid, ProductStock>
        {
            [PastaId]  = new(PastaId,  600m, GramUnitId, SoonestExpiry: null),
            [TomatoId] = new(TomatoId, 600m, GramUnitId, SoonestExpiry: null),
            [GarlicId] = new(GarlicId, 5m,   EachUnitId, SoonestExpiry: today.AddDays(-3)),
        };

    /// <summary>
    /// Stock snapshots for the "unit gap" scenario (plantry-z2sr): Garlic has 800g on hand (a WEIGHT),
    /// but the recipe calls for 3 "ea" (a COUNT) and no weight↔count conversion exists — the identity
    /// <see cref="FakeDetailUnitConverter"/> fails across the two units. The row must read as a unit gap
    /// ("Can't compare units" + popover), not the flat "Not in your pantry". Pasta/Tomatoes InStock.
    /// </summary>
    public static IReadOnlyDictionary<Guid, ProductStock> StockWithUnitGap(DateOnly today) =>
        new Dictionary<Guid, ProductStock>
        {
            [PastaId]  = new(PastaId,  600m, GramUnitId, SoonestExpiry: null),
            [TomatoId] = new(TomatoId, 600m, GramUnitId, SoonestExpiry: null),
            // Garlic on hand in grams while the recipe line is in "ea" → no conversion path → unit gap.
            [GarlicId] = new(GarlicId, 800m, GramUnitId, SoonestExpiry: null),
        };

    /// <summary>
    /// Price points for the fixture. Pasta priced; Tomatoes priced; Garlic not priced → Partial.
    /// Pasta: $2/kg = $0.002/g → 400g → $0.80 total.
    /// Tomatoes: $1.50/kg = $0.0015/g → 500g → $0.75 total.
    /// Total = $1.55, /4 servings = $0.3875/serving.
    /// </summary>
    public static IReadOnlyDictionary<Guid, PricePoint> Prices() =>
        new Dictionary<Guid, PricePoint>
        {
            [PastaId]  = new(PastaId,  Price: 2.00m,  Quantity: 1000m, UnitId: GramUnitId, UnitPrice: 0.002m),
            [TomatoId] = new(TomatoId, Price: 1.50m,  Quantity: 1000m, UnitId: GramUnitId, UnitPrice: 0.0015m),
            // GarlicId intentionally omitted → Partial cost.
        };

    /// <summary>Price points with all products priced → Full cost.</summary>
    public static IReadOnlyDictionary<Guid, PricePoint> PricesFull() =>
        new Dictionary<Guid, PricePoint>
        {
            [PastaId]  = new(PastaId,  Price: 2.00m,  Quantity: 1000m, UnitId: GramUnitId, UnitPrice: 0.002m),
            [TomatoId] = new(TomatoId, Price: 1.50m,  Quantity: 1000m, UnitId: GramUnitId, UnitPrice: 0.0015m),
            [GarlicId] = new(GarlicId, Price: 0.50m,  Quantity: 1m,    UnitId: EachUnitId, UnitPrice: 0.50m),
        };

    /// <summary>No price points → nothing costable is priced → CostCompleteness.None (dash cell).</summary>
    public static IReadOnlyDictionary<Guid, PricePoint> PricesNone() =>
        new Dictionary<Guid, PricePoint>();

    /// <summary>
    /// Only Pasta priced (Tomatoes AND Garlic un-priced) → still Partial, but with TWO distinct missing
    /// products instead of one (plantry-rpg8) — pins the plural branch of the Partial popover's bolded
    /// count ("N ingredients … aren't priced … their prices"), complementing the base <see cref="Prices"/>
    /// fixture's single-missing-product (singular) case.
    /// </summary>
    public static IReadOnlyDictionary<Guid, PricePoint> PricesPastaOnly() =>
        new Dictionary<Guid, PricePoint>
        {
            [PastaId] = new(PastaId, Price: 2.00m, Quantity: 1000m, UnitId: GramUnitId, UnitPrice: 0.002m),
        };

    // ── Ratings (plantry-zlwp.3) ────────────────────────────────────────────────

    /// <summary>The signed-in test user's id — matches <c>TestAuthHandler</c>'s fixed NameIdentifier claim.</summary>
    public static readonly Guid CurrentUserId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");

    public static readonly Guid AlexId = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    public static readonly Guid SamId  = Guid.Parse("dddddddd-0000-0000-0000-000000000004");

    /// <summary>
    /// Ratings for the multi-member household-summary render path: the current user (4 stars) and Alex
    /// (5 stars) have rated; Sam has not — exercises the popover's "not rated" row and a non-1.0-decimal
    /// average (4.5). <paramref name="recipeId"/> is the RUNTIME recipe id (<c>Recipe.Id</c>) — NOT the
    /// static <see cref="RecipeId"/> constant above, which <see cref="Build"/> never actually assigns
    /// (<c>Recipe.Create</c> mints its own id); a rating fixture keyed on the static constant would
    /// silently match no recipe and every rating-view assertion would degrade to the empty/unrated state.
    /// </summary>
    public static IReadOnlyList<RecipesDomain.RecipeRating> RatedByMeAndAlex(RecipesDomain.RecipeId recipeId) =>
    [
        RecipesDomain.RecipeRating.Create(HouseholdId.From(HouseholdAId), recipeId, CurrentUserId, 4, SystemClock.Instance),
        RecipesDomain.RecipeRating.Create(HouseholdId.From(HouseholdAId), recipeId, AlexId, 5, SystemClock.Instance),
    ];

    /// <summary>Only Alex has rated (5 stars) — I haven't; exercises the grey-ghost --out pill flavour.</summary>
    public static IReadOnlyList<RecipesDomain.RecipeRating> RatedByAlexOnly(RecipesDomain.RecipeId recipeId) =>
    [
        RecipesDomain.RecipeRating.Create(HouseholdId.From(HouseholdAId), recipeId, AlexId, 5, SystemClock.Instance),
    ];

    /// <summary>The three-member household directory backing the rating fixtures above.</summary>
    public static IReadOnlyList<Plantry.Identity.Application.HouseholdMember> ThreeMemberHousehold() =>
    [
        new Plantry.Identity.Application.HouseholdMember(CurrentUserId, "Michael", "M"),
        new Plantry.Identity.Application.HouseholdMember(AlexId, "Alex", "A"),
        new Plantry.Identity.Application.HouseholdMember(SamId, "Sam", "S"),
    ];
}

/// <summary>
/// In-memory <see cref="ITagRepository"/> for the recipe detail and editor L4 tests.
/// <see cref="ResolveNamesAsync"/> returns the dictionary the fixture defines, filtered to
/// the requested ids — mirroring the real household-scoped query.
/// <see cref="ListAllAsync"/> returns the optional <paramref name="activeTags"/> list (active-only
/// filter applied in-memory), enabling the editor's tag picker dropdown to be populated in tests.
/// </summary>
public sealed class FakeTagRepository(
    IReadOnlyDictionary<TagId, string> tagNames,
    IReadOnlyList<Tag>? activeTags = null) : ITagRepository
{
    public Task<Tag?> FindByNameAsync(HouseholdId householdId, string name, CancellationToken ct = default) =>
        Task.FromResult<Tag?>(null);

    public Task<Tag?> GetByIdAsync(TagId id, CancellationToken ct = default) =>
        Task.FromResult(activeTags?.FirstOrDefault(t => t.Id == id));

    public Task<IReadOnlyDictionary<TagId, string>> ResolveNamesAsync(
        IReadOnlyList<TagId> ids, CancellationToken ct = default)
    {
        IReadOnlyDictionary<TagId, string> result = ids
            .Where(tagNames.ContainsKey)
            .ToDictionary(id => id, id => tagNames[id]);
        return Task.FromResult(result);
    }

    public Task AddAsync(Tag tag, CancellationToken ct = default) => Task.CompletedTask;

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlyList<Tag>> ListAllAsync(bool activeOnly = false, CancellationToken ct = default)
    {
        var all = activeTags ?? [];
        IReadOnlyList<Tag> result = activeOnly
            ? all.Where(t => !t.IsArchived).OrderBy(t => t.Name).ToList()
            : all.OrderBy(t => t.Name).ToList();
        return Task.FromResult(result);
    }
}

/// <summary>
/// In-memory <see cref="IRecipeRepository"/> for the recipe detail L4 tests.
/// Only returns the fixture recipe when the household and id match, mirroring the
/// real household-scoped query-filter + RLS behaviour.
/// </summary>
public sealed class FakeRecipeRepository(ITenantContext tenant, Recipe recipe) : IRecipeRepository
{
    public Task AddAsync(Recipe r, CancellationToken ct = default) => Task.CompletedTask;

    public Task<Recipe?> GetByIdAsync(RecipeId id, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is not { } hid) return Task.FromResult<Recipe?>(null);
        if (recipe.HouseholdId.Value != hid)   return Task.FromResult<Recipe?>(null);
        if (recipe.Id != id)                   return Task.FromResult<Recipe?>(null);
        return Task.FromResult<Recipe?>(recipe);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> NameExistsAsync(HouseholdId householdId, string name, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<Recipe>> ListForBrowseAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Recipe>>([]);

    public Task<IReadOnlySet<RecipeId>> ListRecipeIdsWithPhotoAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlySet<RecipeId>>(new HashSet<RecipeId>());

    public Task<bool> AnyForHouseholdAsync(HouseholdId householdId, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyDictionary<RecipeId, string>> GetRecipeNamesByIdAsync(
        IReadOnlyList<RecipeId> ids, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<RecipeId, string>>(new Dictionary<RecipeId, string>());

    public Task<IReadOnlyList<RecipeInclusionEdge>> ListInclusionEdgesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RecipeInclusionEdge>>([]);

    public Task<IReadOnlySet<RecipeId>> GetIncluderIdsAsync(
        RecipeId subRecipeId, bool transitive = false, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlySet<RecipeId>>(new HashSet<RecipeId>());
}

/// <summary>
/// In-memory <see cref="ICatalogProductReader"/> for the recipe detail L4 tests. Resolves the batch
/// summary/unit-code paths the Detail page uses from the fixture's product and unit-code maps,
/// filtered to the requested ids — mirroring the real household-scoped queries.
/// </summary>
public sealed class FakeCatalogProductReader(
    IReadOnlyDictionary<Guid, CatalogProduct> products,
    IReadOnlyDictionary<Guid, string> unitCodes,
    IReadOnlyDictionary<Guid, bool>? unitStyles = null,
    IReadOnlySet<Guid>? produced = null)
    : ICatalogProductReader
{
    /// <summary>
    /// Ids reported as home-produced (<c>Product.IsProduced</c>) by <see cref="ResolveSummariesAsync"/>
    /// (plantry-4osq). Empty by default so every existing L4 scenario is unaffected; a scenario opts a
    /// specific product in via the <paramref name="produced"/> constructor set — mirrors
    /// <c>FakeCatalogProductReader.MarkProduced</c> in the Unit test-doubles file.
    /// </summary>
    private readonly IReadOnlySet<Guid> _produced = produced ?? new HashSet<Guid>();

    public Task<CatalogProduct?> FindAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult(products.GetValueOrDefault(productId));

    public Task<IReadOnlyDictionary<Guid, CatalogProduct>> FindManyWithVariantsAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, CatalogProduct> result = productIds.Distinct()
            .ToDictionary(id => id, id => products.GetValueOrDefault(id) ??
                new CatalogProduct(id, string.Empty, false, Guid.CreateVersion7(), null, false, []));
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<CatalogProductCandidate>> SearchAsync(
        string nameQuery, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogProductCandidate>>([]);

    public Task<IReadOnlyDictionary<Guid, CatalogProductSummary>> ResolveSummariesAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, CatalogProductSummary> result = productIds
            .Where(products.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => new CatalogProductSummary(
                id, products[id].Name, products[id].TrackStock, _produced.Contains(id)));
        return Task.FromResult(result);
    }

    public Task<IReadOnlyDictionary<Guid, string>> ResolveUnitCodesAsync(
        IReadOnlyList<Guid> unitIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, string> result = unitIds
            .Where(unitCodes.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => unitCodes[id]);
        return Task.FromResult(result);
    }

    public Task<IReadOnlyDictionary<Guid, bool>> ResolveUnitDisplayStylesAsync(
        IReadOnlyList<Guid> unitIds, CancellationToken ct = default)
    {
        var styles = unitStyles ?? new Dictionary<Guid, bool>();
        IReadOnlyDictionary<Guid, bool> result = unitIds
            .Where(styles.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => styles[id]);
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<CatalogUnitOption>> ListUnitsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogUnitOption>>([]);

    public Task<IReadOnlyList<CatalogGroupOption>> ListGroupsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogGroupOption>>([]);

    public Task<IReadOnlyList<CatalogCategoryOption>> ListCategoriesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CatalogCategoryOption>>([]);
}

/// <summary>
/// In-memory <see cref="IInventoryStockReader"/> for the recipe detail L4 tests.
/// </summary>
public sealed class FakeDetailStockReader(IReadOnlyDictionary<Guid, ProductStock> stock)
    : IInventoryStockReader
{
    public Task<ProductStock?> FindStockAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult(stock.GetValueOrDefault(productId));

    public Task<IReadOnlyDictionary<Guid, ProductStock>> FindStockBatchAsync(
        IReadOnlyList<Guid> productIds, CancellationToken ct = default)
    {
        IReadOnlyDictionary<Guid, ProductStock> result = productIds
            .Where(stock.ContainsKey)
            .ToDictionary(id => id, id => stock[id]);
        return Task.FromResult(result);
    }
}

/// <summary>
/// In-memory <see cref="IPriceReader"/> for the recipe detail L4 tests.
/// </summary>
public sealed class FakeDetailPriceReader(IReadOnlyDictionary<Guid, PricePoint> prices) : IPriceReader
{
    public Task<PricePoint?> FindLatestAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult(prices.GetValueOrDefault(productId));
}

/// <summary>
/// Identity <see cref="IUnitConverter"/> for the recipe detail L4 tests —
/// same-unit converts to itself. Sufficient for fixture where ingredient unit == product default unit.
/// </summary>
public sealed class FakeDetailUnitConverter : IUnitConverter
{
    public Task<Plantry.SharedKernel.Result<decimal>> ConvertAsync(
        Guid productId, decimal amount, Guid fromUnitId, Guid toUnitId, CancellationToken ct = default) =>
        Task.FromResult(fromUnitId == toUnitId
            ? Plantry.SharedKernel.Result<decimal>.Success(amount)
            : Plantry.SharedKernel.Result<decimal>.Failure(
                Plantry.SharedKernel.Error.Custom("Test.NoPath", "No unit conversion path.")));
}

/// <summary>
/// Empty <see cref="ISubstitutionReader"/> for the recipe detail L4 tests (plantry-aqpa.2) — no fixture
/// scenario exercises substitution edges yet, so every product id resolves to "no substitutes",
/// matching the fixture's existing mixed-status shape byte-for-byte.
/// </summary>
public sealed class FakeDetailSubstitutionReader : ISubstitutionReader
{
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>> ListByTargetProductIdsAsync(
        IReadOnlyList<Guid> targetProductIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<SubstitutionEdge>>>(
            new Dictionary<Guid, IReadOnlyList<SubstitutionEdge>>());

    public Task<IReadOnlyList<SubstitutionEdge>> ListTouchingProductAsync(Guid productId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SubstitutionEdge>>([]);
}
