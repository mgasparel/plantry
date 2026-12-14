using Microsoft.Extensions.Logging;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Application;

/// <summary>
/// Application service that drives the J4 Cook-a-Recipe flow (recipes-domain-model.md §7).
/// <para>
/// Flow (anchor-first, plantry-292b):
/// <list type="number">
/// <item>Opportunistic reconciliation sweep (292c): re-drives any Pending lines from interrupted
/// prior cooks before starting the new cook, so stale Pending lines are cleared at the earliest
/// opportunity without needing a background poller (ADR-010).</item>
/// <item>Applies <c>ServingsScale = desiredServings / recipe.DefaultServings</c> to each ingredient's
/// required quantity.</item>
/// <item>Accepts caller-supplied <see cref="IngredientResolution"/>[] — the Variant Disambiguation
/// Picker output (C7/C11). Each resolution maps one recipe ingredient to one or more variant
/// allocations (<c>variantProductId, quantity, unitId</c>). When no resolution is supplied for an
/// ingredient, default auto-selection (C7) is applied: the ingredient's own product is used with
/// its scaled quantity.</item>
/// <item>Mints the <see cref="CookEvent"/> and adds all planned <see cref="CookConsumeLine"/>
/// children in <see cref="CookConsumeLineStatus.Pending"/> state.</item>
/// <item>Persists the <see cref="CookEvent"/> + its Pending lines in ONE Recipes transaction
/// (the anchor commit) — before any Inventory consume call runs (292b L2).</item>
/// <item>For each Pending line: calls <see cref="IInventoryConsumer.ConsumeAsync"/>; marks the
/// line <see cref="CookConsumeLineStatus.Applied"/> (with any shortfall) on success,
/// <see cref="CookConsumeLineStatus.DeferredUnitGap"/> on <see cref="DeferredUnitGapException"/>
/// (no conversion bridges the unit gap — owed until a conversion lands, plantry-qll2.6), or
/// <see cref="CookConsumeLineStatus.Shorted"/> on <see cref="InvalidOperationException"/>
/// (no-stock). Persists the updated statuses in a second Recipes transaction.</item>
/// <item>Skips untracked staples entirely (C12).</item>
/// </list>
/// </para>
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
    ReconcilePendingCooks reconciler,
    ApplyDeferredUnitGaps deferredUnitGaps,
    ILogger<CookRecipe> logger,
    Plantry.Pantry.Application.IHouseholdDefaultProducedCategoryReader? producedCategory = null)
{
    public async Task<CookRecipeResult> ExecuteAsync(CookRecipeCommand command, CancellationToken ct = default)
    {
        if (tenant.HouseholdId is not { } householdGuid)
        {
            logger.LogWarning("Cook rejected — no authenticated household.");
            return new CookRecipeResult.Invalid(Error.Unauthorized);
        }
        var household = HouseholdId.From(householdGuid);

        // Opportunistic reconciliation sweep (292c): re-drive any Pending lines from interrupted prior
        // cooks before this one. Best-effort — see TrySweepPendingCooksAsync.
        await TrySweepPendingCooksAsync(ct);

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

        // Opportunistic deferred unit-gap self-heal (plantry-qll2.6): retro-apply any DeferredUnitGap
        // consume lines whose product is in this cook's candidate set. Best-effort — see
        // TryHealDeferredUnitGapsAsync.
        await TryHealDeferredUnitGapsAsync(allCandidateIds, command.RecipeId, ct);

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

        // ── Anchor-first: add all consume lines as Pending, then commit (292b) ───
        // Stage the CookEvent and all Pending CookConsumeLines in a single Recipes
        // transaction BEFORE any inventory call runs. If the process dies mid-cook,
        // a reconciler (292c) can detect Pending lines and re-drive them idempotently
        // via the sourceLineRef token (292a).
        foreach (var target in consumeTargets)
            cookEvent.AddConsumeLine(
                target.IngredientId.Value, target.ProductId, target.Quantity, target.UnitId, target.SourceRecipeId);

        // ── Just-in-time yield-product resolution (plantry-iejb) ──────────────────
        // The leftovers block now renders for every recipe, not just ones with a declared yield
        // (recipe-composition.md §9 extension). When the recipe already declares a yield, its product/
        // unit are used unchanged (854a, untouched below). When it does not, and the user is storing a
        // positive quantity, resolve — and persist onto the recipe via SetYield so future cooks skip the
        // prompt (Y1) — either the existing product the user picked or a freshly minted
        // "«Recipe» (leftovers)" tracked product (unit = the household's serving unit, "srv"). Resolution
        // failure never blocks the cook (C8/R9 mirror): nothing is persisted, and the produce line staged
        // below carries Guid.Empty when nothing resolved — Inventory's own unknown-product check
        // (Catalog.UnknownProduct) then marks it Failed exactly like today's unknown-yield-product path.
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
                        ?? throw new InvalidOperationException("No serving unit available for the leftovers product.");

                    var matches = await products.SearchAsync(leftoverName, ct);
                    var match = matches.FirstOrDefault(m =>
                        m.TrackStock && string.Equals(m.Name, leftoverName, StringComparison.OrdinalIgnoreCase));
                    Guid? categoryId = null;
                    if (producedCategory is not null)
                    {
                        try
                        {
                            categoryId = await producedCategory.GetDefaultProducedCategoryIdAsync(ct);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // Category settings are optional metadata. A stale or unavailable setting
                            // must never prevent cooking or creation of the leftovers product.
                            logger.LogWarning(ex,
                                "Cook {RecipeId}: produced-product category could not be resolved; creating an uncategorized product.",
                                recipe.Id.Value);
                        }
                    }

                    var newProductId = match?.Id
                        ?? await catalogWriter.CreateTrackedProductAsync(leftoverName, countUnit.Id, categoryId, isProduced: true, ct: ct);

                    var setResult = recipe.SetYield(newProductId, declaredQty, countUnit.Id, clock);
                    if (setResult.IsSuccess)
                    {
                        resolvedYieldProductId = newProductId;
                        resolvedYieldUnitId = countUnit.Id;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex,
                        "Cook {RecipeId}: just-in-time yield-product creation failed; leftovers recorded Failed this cook.",
                        recipe.Id.Value);
                }
            }
        }

        // ── Yield-on-cook produce line (plantry-854a, recipe-composition.md §9) ──
        // A positive stored quantity always stages a Pending produce line in THIS anchor commit — before
        // the produce call runs — so it is reconcilable on interruption exactly like a consume line
        // (292b). An unresolved product (declaration/creation/pick all absent or failed above) stages
        // Guid.Empty, which Inventory's AddStockCommand rejects as Catalog.UnknownProduct — the line is
        // then driven to Failed by the same tolerant mapping every other unknown-yield-product case uses.
        // Storing 0 adds nothing (no line staged at all).
        var storeYield = command.StoredYieldQuantity > 0m;
        if (storeYield)
            cookEvent.AddProduceLine(
                resolvedYieldProductId ?? Guid.Empty,
                command.StoredYieldQuantity,
                resolvedYieldUnitId ?? Guid.Empty,
                command.StoredYieldExpiry);

        // Blessed multi-aggregate co-commit (plantry-kw52, ADR-010): when the just-in-time yield
        // resolution above called recipe.SetYield(...) (:182/:216), that Recipe-aggregate mutation is
        // still tracked, unsaved, on this same scoped PlantryDbContext (recipes/cookEvents share one
        // context, ctor above). The SaveChangesAsync below therefore flushes BOTH the Recipe (SetYield)
        // and this CookEvent anchor in ONE transaction. This is intentional, not an oversight: it is
        // part of the sanctioned cook-orchestration fan-out ADR-010 names, not the "each downstream call
        // is its own transaction" case (that clause governs the Inventory/Shopping calls AFTER this
        // anchor, not the anchor commit itself — see ADR-010's Recipes aggregate bullet and its
        // 2026-07-25 amendment). No invariant spans Recipe and CookEvent, so atomicity is strictly
        // desirable here: splitting SetYield into its own prior transaction would let a yield-product
        // mapping persist for a cook that then fails to anchor (recorded a yield for a cook that never
        // happened), while splitting it after would let the anchor commit while SetYield fails
        // (cook happened, yield forgotten). One flush guarantees both are durable together or not at all.
        await cookEvents.AddAsync(cookEvent, ct);
        await cookEvents.SaveChangesAsync(ct); // ← anchor commit: CookEvent + Pending consume & produce lines are durable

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

        // Persist the line status transitions (Applied / Shorted) — second Recipes commit.
        await cookEvents.SaveChangesAsync(ct);

        // ── Execute produces; transition each produce line to Applied or Failed (854a) ──
        // Mirrors the consume loop above: each Pending produce line drives one inventory ADD via
        // IInventoryProducer, idempotent through its sourceLineRef token (the line's own Id). A produce
        // that cannot be recorded (unknown product / cannot hold stock / no location) is marked Failed and
        // the cook proceeds — a stored yield never blocks the cook, mirroring shortfall tolerance (C8/R9).
        if (cookEvent.ProduceLines.Count > 0)
        {
            foreach (var produceLine in cookEvent.ProduceLines)
            {
                // Same driver-owned mapping as the consume loop (plantry-dq16): CookLineDriver drives the
                // produce and marks the line Applied/Failed; this loop owns only how loudly to log a failure.
                var outcome = await lineDriver.DriveProduceAsync(
                    produceLine, cookEvent.Id.Value, command.UserId, ct);

                if (outcome.Status == CookProduceDriveStatus.Failed)
                    // Logged at Warning so a systematically failing produce is visible without failing the
                    // whole cook — a stored yield never blocks the cook (mirrors shortfall tolerance, C8/R9).
                    logger.LogWarning(outcome.Failure,
                        "Yield produce failed for cook {CookEventId}, product {ProductId} — recorded Failed; cook proceeds.",
                        cookEvent.Id.Value, produceLine.ProductId);
            }

            // Persist the produce line status transitions — third Recipes commit.
            await cookEvents.SaveChangesAsync(ct);
        }

        DomainTelemetry.RecipesCooked.Add(1);

        var shortedCount = lineResults.Count(l => l.ShortfallAmount == l.RequestedQuantity);
        logger.LogInformation(
            "Recipe cooked. CookEventId: {CookEventId}, RecipeId: {RecipeId}, Servings: {Servings}, Lines: {LineCount}, Shorted: {ShortedCount}, AdHocAdded: {AdHocAdded}.",
            cookEvent.Id.Value, recipe.Id.Value, servingsCooked, lineResults.Count, shortedCount, adHocLines.Count);

        return new CookRecipeResult.Cooked(cookEvent.Id, servingsCooked, lineResults);
    }

    /// <summary>
    /// Opportunistic reconciliation sweep (292c): re-drives any Pending consume lines from interrupted
    /// prior cooks before starting a new cook, so stale Pending lines clear at the earliest opportunity
    /// without a background poller (ADR-010). No-op when nothing is pending. Best-effort — non-cancellation
    /// failures are swallowed so a stuck reconciliation never blocks the new cook.
    /// <see cref="OperationCanceledException"/> propagates: if the request is cancelled there is no point
    /// continuing the new cook either.
    /// </summary>
    private async Task TrySweepPendingCooksAsync(CancellationToken ct)
    {
        try { await reconciler.ExecuteAsync(ct); }
        catch (OperationCanceledException) { throw; }
        catch { /* reconciliation is best-effort; do not block the new cook */ }
    }

    /// <summary>
    /// Opportunistic deferred unit-gap self-heal (plantry-qll2.6): retro-applies any DeferredUnitGap consume
    /// lines from prior cooks whose product is in <paramref name="candidateProductIds"/> — a conversion for
    /// the pair may have landed since (AI-seeded or user-entered) without the application trigger
    /// firing (e.g. a failed background step). This is the self-healing net (ADR-014 "recoverable from
    /// durable state"): any missed trigger settles on the next cook that touches the product. Best-effort —
    /// a failure here must never block the new cook; <see cref="OperationCanceledException"/> still propagates.
    /// </summary>
    private async Task TryHealDeferredUnitGapsAsync(
        IReadOnlyCollection<Guid> candidateProductIds, RecipeId recipeId, CancellationToken ct)
    {
        if (candidateProductIds.Count == 0)
            return;

        try { await deferredUnitGaps.ExecuteAsync(candidateProductIds, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Best-effort: never block the new cook. Logged (not swallowed silently) so a systematically
            // failing self-heal — which would leave stock quietly diverging — is visible to operators.
            logger.LogWarning(ex,
                "Opportunistic deferred unit-gap self-heal failed at cook entry for recipe {RecipeId}; a application trigger or the next cook recovers from durable state.",
                recipeId.Value);
        }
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
public abstract record CookRecipeResult
{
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
