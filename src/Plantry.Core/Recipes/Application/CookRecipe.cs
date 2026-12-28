using Microsoft.Extensions.Logging;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Application;

/// <summary>
/// Applies the recipe yield, stock changes, journal and completed cook event atomically.
/// Known shortfalls and unresolvable unit conversions are recorded as line outcomes.
/// </summary>
public sealed class CookRecipe(
    IRecipeRepository recipes,
    ICookEventRepository cookEvents,
    CookLineDriver lineDriver,
    ICatalogProductReader products,
    ICatalogWriter catalogWriter,
    RecipeExpansionService expansion,
    IClock clock,
    ITenantContext tenant,
    ICommandTransaction transaction,
    ApplyDeferredUnitGaps deferredUnitGaps,
    ILogger<CookRecipe> logger,
    Plantry.Pantry.Application.IHouseholdDefaultProducedCategoryReader? producedCategory = null)
{
    public async Task<CookRecipeResult> ExecuteAsync(CookRecipeCommand command, CancellationToken ct = default)
    {
        var result = await transaction.RunAsync(token => CookAsync(command, token), ct);
        if (result is CookRecipeResult.Cooked cooked)
        {
            DomainTelemetry.RecipesCooked.Add(1);
            logger.LogInformation(
                "Recipe cooked. CookEventId: {CookEventId}, RecipeId: {RecipeId}, Servings: {Servings}, Lines: {LineCount}, Shorted: {ShortedCount}, AdHocAdded: {AdHocAdded}.",
                cooked.CookEventId.Value, command.RecipeId.Value, cooked.ServingsCooked, cooked.LineResults.Count,
                cooked.LineResults.Count(l => l.ShortfallAmount == l.RequestedQuantity), command.AdHocLines?.Count ?? 0);
        }
        return result;
    }

    private async Task<CookRecipeResult> CookAsync(CookRecipeCommand command, CancellationToken ct)
    {
        if (tenant.HouseholdId is not { } householdGuid)
        {
            logger.LogWarning("Cook rejected — no authenticated household.");
            return new CookRecipeResult.Invalid(Error.Unauthorized);
        }
        var household = HouseholdId.From(householdGuid);

        if (command.DesiredServings < 1)
        {
            logger.LogWarning(
                "Cook rejected for recipe {RecipeId} — invalid servings {DesiredServings}.",
                command.RecipeId.Value, command.DesiredServings);
            return new CookRecipeResult.Invalid(
                Error.Custom("Recipes.InvalidServings", "Desired servings must be at least 1."));
        }

        var recipe = await recipes.GetByIdAsync(command.RecipeId, ct);
        if (recipe is null)
        {
            logger.LogWarning("Cook failed — recipe {RecipeId} not found.", command.RecipeId.Value);
            return new CookRecipeResult.Invalid(Error.NotFound);
        }

        // ── ServingsScale ────────────────────────────────────────────────────────
        var scale = (decimal)command.DesiredServings / recipe.DefaultServings;
        var servingsCooked = command.DesiredServings;

        // ── Expand the recipe to flat product-level lines (D4 choke point) ────────
        // Every consume target is built from the EXPANDED view (recipe-composition.md §6): a flat recipe
        // expands to its own direct ingredients (empty path, factor 1), so behaviour is unchanged; a
        // recipe with inclusions expands to the sub-recipes' products, each pre-scaled by the product of
        // (Inclusion.Servings / sub.DefaultServings) factors along its path. ServingsScale is applied ON
        // TOP of those factors below. Nothing here learns recursion — the expansion service owns it.
        var expandResult = await expansion.ExpandAsync(recipe.Id, ct);
        if (expandResult.IsFailure)
        {
            // Defensive: a missing sub-recipe or an in-memory cycle (N4 should prevent the latter at save).
            logger.LogWarning(
                "Cook failed for recipe {RecipeId} — expansion error {ErrorCode}.",
                command.RecipeId.Value, expandResult.Error.Code);
            return new CookRecipeResult.Invalid(expandResult.Error);
        }
        var expandedLines = expandResult.Value;

        // Ad-hoc added products (plantry-7zjm): existing catalog products the user added to THIS cook
        // via the Cook-page search picker. They participate in the same catalog TrackStock resolution,
        // opportunistic deferred-unit-gap self-heal round-trip, and consume planning as recipe
        // ingredients — no special-casing (the planner materializes them into consume targets).
        var adHocLines = command.AdHocLines ?? [];

        // ── Batch-resolve TrackStock for all candidate product IDs in one round-trip ──
        // The planner (CookConsumePlanner) collects every product id this cook could touch — each
        // expanded line's own product plus every explicit variant allocation (C11) plus every ad-hoc
        // product — applying the same whole-inclusion-skip (D7) and untracked (C12) filtering it uses
        // when planning, so the resolution set and the plan agree. Resolve them all at once via
        // ResolveSummariesAsync (one catalog round-trip) — the planner checks TrackStock from the result.
        var allCandidateIds = CookConsumePlanner.CollectCandidateProductIds(
            expandedLines, command.Resolutions, adHocLines);

        var catalogSummaries = await products.ResolveSummariesAsync(allCandidateIds.ToList(), ct);

        // ── Mint CookEvent up-front — its Id is the sourceRef on every consume ───
        var cookEventResult = CookEvent.Record(
            recipe.Id, household, servingsCooked, command.UserId, clock, command.PlannedDishId);
        if (cookEventResult.IsFailure)
        {
            // Defensive guard: CookEvent.Record only fails on servingsCooked < 1, which
            // DesiredServings is already validated against above — so reaching here means an
            // invariant drifted (or Record grew a new failure mode). Log at Error, not Warning.
            logger.LogError(
                "Cook failed for recipe {RecipeId} — CookEvent.Record rejected unexpectedly: {ErrorCode}.",
                command.RecipeId.Value, cookEventResult.Error.Code);
            return new CookRecipeResult.Invalid(cookEventResult.Error);
        }

        var cookEvent = cookEventResult.Value;

        // ── Plan the consume targets (ONE pure call) ─────────────────────────────
        // The rule matrix — C7 default auto-selection, C9 per-line skip, C11 variant split/swap,
        // C12 untracked/unknown skip, D7 whole-inclusion skip, D8 provenance, plus ad-hoc
        // materialization (plantry-7zjm) — lives in CookConsumePlanner as a pure function of the data
        // resolved above. No IO here; the orchestrator only feeds it what it already loaded.
        var consumeTargets = CookConsumePlanner.Plan(
            expandedLines, command.Resolutions, adHocLines, catalogSummaries, scale);

        // The event and line IDs are generated in memory, so stock provenance needs no early save.
        foreach (var target in consumeTargets)
            cookEvent.AddConsumeLine(
                target.IngredientId.Value, target.ProductId, target.Quantity, target.UnitId, target.SourceRecipeId);

        // A user storing leftovers can pick an existing tracked product or ask us to create one.
        // Only expected selection errors are tolerated. Infrastructure failures abort the cook.
        var resolvedYieldProductId = recipe.YieldProductId;
        var resolvedYieldUnitId = recipe.YieldUnitId;

        if (recipe.YieldProductId is null && command.StoredYieldQuantity > 0m)
        {
            // The declared-yield quantity is expressed per DefaultServings (854a); back-scale this
            // cook's stored amount so a future recipe-launched cook's SuggestedQuantity prefill stays sane.
            var declaredQty = scale > 0m ? command.StoredYieldQuantity / scale : command.StoredYieldQuantity;

            if (command.PickedYieldProductId is { } pickedId)
            {
                var picked = await products.FindAsync(pickedId, ct);
                if (picked is { TrackStock: true })
                {
                    var setResult = recipe.SetYield(picked.Id, declaredQty, picked.DefaultUnitId, clock);
                    if (setResult.IsSuccess)
                    {
                        resolvedYieldProductId = picked.Id;
                        resolvedYieldUnitId = picked.DefaultUnitId;
                    }
                    else
                        logger.LogWarning(
                            "Cook {RecipeId}: picked yield product {ProductId} rejected by SetYield ({ErrorCode}); leftovers recorded Failed this cook.",
                            recipe.Id.Value, pickedId, setResult.Error.Code);
                }
                else
                    logger.LogWarning(
                        "Cook {RecipeId}: picked yield product {ProductId} is unknown or untracked; leftovers recorded Failed this cook.",
                        recipe.Id.Value, pickedId);
            }
            else
            {
                // One-tap default (no explicit pick): reuse a same-named tracked product if one already
                // exists (defensive — mirrors AuthorRecipe.ApplyYieldAsync's re-enablement guard),
                // otherwise auto-create it via the same Catalog anti-corruption port Author uses (Gate 2).
                try
                {
                    var leftoverName = $"{recipe.Name} (leftovers)";
                    var units = await products.ListUnitsAsync(ct);
                    var countUnit = units.FirstOrDefault(u => u.Code == "srv")
                        ?? throw new YieldRejectedException("No serving unit available for the leftovers product.");

                    var matches = await products.SearchAsync(leftoverName, ct);
                    var match = matches.FirstOrDefault(m =>
                        m.TrackStock && string.Equals(m.Name, leftoverName, StringComparison.OrdinalIgnoreCase));
                    var categoryId = producedCategory is null || match is not null
                        ? null
                        : await producedCategory.GetDefaultProducedCategoryIdAsync(ct);

                    var newProductId = match?.Id
                        ?? await catalogWriter.CreateTrackedProductAsync(leftoverName, countUnit.Id, categoryId, isProduced: true, ct: ct);

                    var setResult = recipe.SetYield(newProductId, declaredQty, countUnit.Id, clock);
                    if (setResult.IsSuccess)
                    {
                        resolvedYieldProductId = newProductId;
                        resolvedYieldUnitId = countUnit.Id;
                    }
                }
                catch (YieldRejectedException ex)
                {
                    logger.LogWarning(ex,
                        "Cook {RecipeId}: just-in-time yield-product creation failed; leftovers recorded Failed this cook.",
                        recipe.Id.Value);
                }
            }
        }

        // An invalid yield selection is recorded as a failed produce line, without adding stock.
        if (command.StoredYieldQuantity > 0m)
            cookEvent.AddProduceLine(
                resolvedYieldProductId ?? Guid.Empty,
                command.StoredYieldQuantity,
                resolvedYieldUnitId ?? Guid.Empty,
                command.StoredYieldExpiry);

        var stockProducts = allCandidateIds.Concat(cookEvent.ProduceLines.Select(line => line.ProductId))
            .Where(id => id != Guid.Empty);
        await transaction.LockInventoryProductsAsync(household, stockProducts, ct);

        // Previously owed deductions must precede the new deductions. Both roll back on failure.
        await deferredUnitGaps.ExecuteAsync(allCandidateIds, ct);

        // ── Execute consumes; transition each line to Applied or Shorted ─────────
        var lineResults = new List<CookLineResult>();

        foreach (var line in cookEvent.ConsumeLines)
        {
            // The exception-to-status mapping (Applied / DeferredUnitGap / Shorted) lives in CookLineDriver
            // (plantry-dq16) so a live cook and a reconcile classify the same failure identically. Never
            // blocks on shortfall (C8/R9); OperationCanceledException propagates. This loop owns only the
            // per-line CookLineResult aggregation for the confirmation UI and the SaveChanges cadence below.
            var outcome = await lineDriver.DriveConsumeAsync(line, cookEvent.Id.Value, command.UserId, ct);

            lineResults.Add(new CookLineResult(
                IngredientId.From(line.IngredientId),
                line.ProductId,
                line.Quantity,
                line.UnitId,
                outcome.ShortfallAmount,
                outcome.ShortfallUnitId));
        }

        foreach (var produceLine in cookEvent.ProduceLines)
        {
            var outcome = await lineDriver.DriveProduceAsync(produceLine, cookEvent.Id.Value, command.UserId, ct);
            if (outcome.Status == CookProduceDriveStatus.Failed)
                logger.LogWarning(outcome.Failure,
                    "Yield rejected for line {LineId} of cook {CookEventId}, product {ProductId}.",
                    produceLine.Id.Value, cookEvent.Id.Value, produceLine.ProductId);
        }

        await cookEvents.AddAsync(cookEvent, ct);
        await cookEvents.SaveChangesAsync(ct);
        return new CookRecipeResult.Cooked(cookEvent.Id, servingsCooked, lineResults);
    }
}

// ── Command ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Input for <see cref="CookRecipe"/>. <see cref="UserId"/> is the identity of the user initiating
/// the cook — captured from the request principal at the Web layer and passed in explicitly so the
/// application service stays free of ASP.NET / ClaimsPrincipal dependencies (O2).
/// <para>
/// <see cref="Resolutions"/> carries the Variant Disambiguation Picker output (C7/C11): one entry per
/// ingredient the user overrode, swapped, skipped, or split. Ingredients absent from the array are
/// resolved via default auto-selection (C7).
/// </para>
/// </summary>
/// <param name="RecipeId">The recipe being cooked.</param>
/// <param name="DesiredServings">
/// The serving count the user selected; used to compute <c>ServingsScale = desired / default</c>.
/// Must be &gt;= 1.
/// </param>
/// <param name="UserId">
/// Identity of the user who initiated the cook — stamped on <see cref="CookEvent.CookedBy"/>
/// and on each Inventory journal row (O2). Passed explicitly from the Web layer; not read from
/// <c>ITenantContext</c> (which only carries household identity).
/// </param>
/// <param name="Resolutions">
/// Per-ingredient overrides. May be empty (all ingredients use default auto-selection). Ordering
/// within the array does not matter — the service indexes by
/// <see cref="IngredientResolution.IngredientId"/>.
/// </param>
/// <param name="AdHocLines">
/// Existing catalog products the user added to THIS cook via the Cook-page search picker (plantry-7zjm).
/// Each is consumed as part of the cook with no source recipe ingredient (the recipe is untouched).
/// Optional — <c>null</c> or empty means no added products. Kept distinct from
/// <see cref="Resolutions"/> (which is keyed by recipe <see cref="IngredientId"/>) precisely because an
/// added line has no ingredient to key on; it materializes into a <see cref="CookConsumeLine"/> with
/// <see cref="CookConsumeLine.IngredientId"/> = <see cref="Guid.Empty"/>.
/// </param>
/// <param name="StoredYieldQuantity">
/// Yield-on-cook (plantry-854a): how much of the recipe's declared yield product the user is STORING as
/// leftover / prepped stock ("cooked 4, eating 2, storing 2"). Expressed in the recipe's
/// <c>YieldUnitId</c>. Zero (the default) — or a recipe with no yield — adds nothing to inventory. Eaten-now
/// portions need no inventory action.
/// </param>
/// <param name="StoredYieldExpiry">
/// User-supplied use-by date for the stored yield lot (plantry-854a); null for none. Ignored when
/// <paramref name="StoredYieldQuantity"/> is zero or the recipe declares no yield.
/// </param>
/// <param name="PlannedDishId">
/// Soft-ref (DM-3) to the MealPlanning <c>PlannedDish</c> this cook fulfills, when the cook was
/// launched from the meal plan (plantry-0eut). Stamped verbatim onto the minted <see cref="CookEvent"/>
/// so the plan UI can later DERIVE cooked state by querying for a CookEvent with this id — no
/// MealPlanning write. Null (the default) for a direct recipe-launched cook — existing callers and
/// behaviour are unchanged.
/// </param>
/// <param name="PickedYieldProductId">
/// No-yield-product gap (plantry-iejb): an EXISTING tracked catalog product the user picked, via the
/// Cook page's product search picker, to store this cook's leftovers under — instead of the one-tap
/// default of minting a fresh "«Recipe» (leftovers)" product. Only meaningful when the recipe does not
/// already declare a yield (<see cref="Recipe.HasYield"/> false) and <see cref="StoredYieldQuantity"/> is
/// positive; ignored otherwise. Persisted onto the recipe via <see cref="Recipe.SetYield"/> on success so
/// the prompt does not reappear on the next cook.
/// </param>
public sealed record CookRecipeCommand(
    RecipeId RecipeId,
    int DesiredServings,
    Guid UserId,
    IReadOnlyList<IngredientResolution> Resolutions,
    IReadOnlyList<AdHocLine>? AdHocLines = null,
    decimal StoredYieldQuantity = 0m,
    DateOnly? StoredYieldExpiry = null,
    Guid? PlannedDishId = null,
    Guid? PickedYieldProductId = null);

/// <summary>
/// One existing catalog product added to a single cook via the Cook-page search picker (plantry-7zjm).
/// Search-only: the product must already exist in the catalog (no net-new product creation from the
/// Cook page). Consumed as part of the cook (<see cref="ConsumeReason.Recipe"/>, sourceRef → the cook)
/// with no source recipe ingredient. Transient — never persisted as an entity; it becomes a
/// <see cref="CookConsumeLine"/> with a <see cref="Guid.Empty"/> ingredient sentinel.
/// </summary>
/// <param name="ProductId">Soft ref → catalog.product (DM-3). Must be an existing, tracked product.</param>
/// <param name="Quantity">Quantity to consume in <paramref name="UnitId"/> — must be &gt; 0.</param>
/// <param name="UnitId">Soft ref → catalog.unit (DM-3) for <paramref name="Quantity"/>.</param>
public sealed record AdHocLine(
    Guid ProductId,
    decimal Quantity,
    Guid UnitId);

// ── Resolution DTOs ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Cook-time resolution for one recipe ingredient (recipes-domain-model.md §6
/// <c>IngredientResolution</c>, C7/C9/C11).
/// <para>
/// <list type="bullet">
/// <item><see cref="IsSkipped"/> = true: drop the ingredient entirely (C9 skip).</item>
/// <item>One or more <see cref="Allocations"/>: target specific variant products — variant
/// disambiguation (C7/C11) or a swap/modify/add (C9).</item>
/// <item>No allocations and not skipped: falls back to default auto-selection as if no resolution
/// were supplied.</item>
/// </list>
/// </para>
/// <para>Transient — never persisted (§6).</para>
/// <para>
/// With recipe composition (recipe-composition.md §4/§6, D6), a resolution is keyed by the
/// <b>path-qualified identity</b> (<see cref="Path"/>, <see cref="IngredientId"/>): direct ingredients of
/// the cooked recipe use an empty <see cref="Path"/>, so pre-composition call sites and form contracts map
/// 1:1 and current cook behaviour is byte-for-byte preserved. A resolution addressing a line inside an
/// inclusion carries the chain of <see cref="InclusionId"/>s down to that line's owning recipe.
/// A <b>whole-inclusion skip</b> (D7) is created via <see cref="WholeInclusionSkip"/>.
/// </para>
/// </summary>
/// <param name="Path">
/// The chain of <see cref="InclusionId"/>s from the cooked recipe down to the resolved line's owning
/// recipe — empty (or null) for a direct ingredient. Matches <c>ExpandedLine.Path</c>.
/// </param>
public sealed record IngredientResolution(
    IngredientId IngredientId,
    bool IsSkipped,
    IReadOnlyList<VariantAllocation> Allocations,
    IReadOnlyList<InclusionId>? Path = null)
{
    /// <summary>
    /// The '/'-joined GUID serialization of <see cref="Path"/> — an EMPTY string for a direct-line
    /// resolution, matching <c>ExpandedLine.PathKey</c> so the two line up as dictionary keys.
    /// </summary>
    public string PathKey => Path is null || Path.Count == 0
        ? string.Empty
        : string.Join('/', Path.Select(p => p.Value));

    /// <summary>
    /// True when this is a whole-inclusion skip (D7): a skip resolution with no specific ingredient (empty
    /// <see cref="IngredientId"/>) addressing an inclusion path PREFIX. <see cref="CookRecipe"/> drops every
    /// expanded line beneath <see cref="Path"/>.
    /// </summary>
    public bool IsWholeInclusionSkip =>
        IsSkipped && IngredientId.Value == Guid.Empty && Path is { Count: > 0 };

    /// <summary>
    /// Builds a whole-inclusion skip (D7) that drops every expanded line whose path is prefixed by
    /// <paramref name="inclusionPath"/> — "not making the cheese tonight" as one action rather than N
    /// per-line skips. <paramref name="inclusionPath"/> is the chain of <see cref="InclusionId"/>s from the
    /// cooked recipe down to (and including) the inclusion being skipped.
    /// </summary>
    public static IngredientResolution WholeInclusionSkip(IReadOnlyList<InclusionId> inclusionPath) =>
        new(IngredientId.From(Guid.Empty), IsSkipped: true, Allocations: [], Path: inclusionPath);
}

/// <summary>
/// One variant allocation within an <see cref="IngredientResolution"/> — the specific product
/// variant and quantity the user chose for this split (C7/C11, DM-19).
/// </summary>
public sealed record VariantAllocation(
    Guid VariantProductId,
    decimal Quantity,
    Guid UnitId);

// ── Result ──────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The outcome of a <see cref="CookRecipe.ExecuteAsync"/> call.
/// <see cref="Cooked"/> on success (even when some lines have shortfalls — shortfalls never block
/// the cook, C8/R9); <see cref="Invalid"/> for a validation failure that precluded any DB write.
/// </summary>
public abstract record CookRecipeResult : IResultOutcome
{
    public bool IsFailure => this is Invalid;
    private CookRecipeResult() { }

    /// <summary>
    /// The cook completed. <see cref="LineResults"/> carries per-line consumed/shortfall data for
    /// the confirmation UI. Lines with <see cref="CookLineResult.HasShortfall"/> = true were
    /// partially satisfied — the cook still proceeded.
    /// </summary>
    public sealed record Cooked(
        CookEventId CookEventId,
        int ServingsCooked,
        IReadOnlyList<CookLineResult> LineResults) : CookRecipeResult;

    /// <summary>Validation failure — no DB write occurred.</summary>
    public sealed record Invalid(Error Error) : CookRecipeResult;
}

/// <summary>
/// Per-line outcome for one consume target — maps an ingredient/variant to the quantity requested
/// and any shortfall that could not be satisfied from the pantry (C8/R9).
/// </summary>
public sealed record CookLineResult(
    IngredientId IngredientId,
    Guid ProductId,
    decimal RequestedQuantity,
    Guid RequestUnitId,
    decimal ShortfallAmount,
    Guid ShortfallUnitId)
{
    public bool HasShortfall => ShortfallAmount > 0m;
}
