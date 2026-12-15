using Microsoft.Extensions.Logging;
using Plantry.Recipes.Domain;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Recipes.Application;

/// <summary>
/// Explicit recovery for Pending lines from cooks interrupted before ADR-026.
/// Existing journal tokens prevent double consumption or duplicate leftovers.
/// New cooks commit their resolved lines and inventory effects atomically.
/// </summary>
public sealed class ReconcilePendingCooks(
    ICookEventRepository cookEvents,
    CookLineDriver lineDriver,
    ITenantContext tenant,
    ILogger<ReconcilePendingCooks> logger)
{
    /// <summary>
    /// Re-drives all Pending consume lines for the current household, transitioning each to
    /// Applied or Shorted, and returns the number of lines reconciled.
    /// </summary>
    /// <returns>
    /// The count of <see cref="CookConsumeLine"/> rows whose status changed during this
    /// reconciliation pass. Zero when there is nothing to do.
    /// </returns>
    public async Task<ReconcileResult> ExecuteAsync(CancellationToken ct = default)
    {
        if (tenant.HouseholdId is null)
            return new ReconcileResult(0);

        // Load all CookEvents that still have at least one Pending line.
        // ConsumeLines are eagerly loaded; the EF query filter applies household isolation.
        var events = await cookEvents.ListWithPendingLinesAsync(ct);
        if (events.Count == 0)
            return new ReconcileResult(0);

        logger.LogInformation(
            "ReconcilePendingCooks found {CookEventCount} cook event(s) with pending lines.",
            events.Count);

        var reconciledCount = 0;

        foreach (var cookEvent in events)
        {
            var pendingLines = cookEvent.ConsumeLines
                .Where(l => l.Status == CookConsumeLineStatus.Pending)
                .ToList();

            var pendingProduceLines = cookEvent.ProduceLines
                .Where(l => l.Status == CookProduceLineStatus.Pending)
                .ToList();

            if (pendingLines.Count == 0 && pendingProduceLines.Count == 0)
                continue;

            foreach (var line in pendingLines)
            {
                // Re-drive via the shared CookLineDriver (plantry-dq16) — the SAME exception-to-status mapping
                // a live cook applies, so a reconcile can never classify a failure differently. Idempotent
                // through the sourceLineRef token (292a): if the consume already committed a journal row with
                // this token the call is a no-op; if it never ran, consume-available deducts whatever stock
                // exists now (C8/R9). This loop owns only the per-outcome log verbosity below.
                var outcome = await lineDriver.DriveConsumeAsync(
                    line, cookEvent.Id.Value, cookEvent.CookedBy, ct);

                switch (outcome.Status)
                {
                    case CookConsumeDriveStatus.DeferredUnitGap:
                        // Owed until a conversion lands (plantry-qll2.6) — not re-attempted as Shorted.
                        logger.LogInformation(
                            "Reconcile line {LineId} for cook {CookEventId} deferred — no conversion bridges the unit gap for product {ProductId}.",
                            line.Id.Value, cookEvent.Id.Value, line.ProductId);
                        break;
                    case CookConsumeDriveStatus.Shorted:
                        // No stock record — marked Shorted so it is not re-attempted on the next pass.
                        logger.LogWarning(
                            "Reconcile line {LineId} for cook {CookEventId} shorted — product {ProductId} has no stock record.",
                            line.Id.Value, cookEvent.Id.Value, line.ProductId);
                        break;
                }

                reconciledCount++;
            }

            // Re-drive Pending yield-on-cook produce lines (plantry-854a). Idempotent through the
            // sourceLineRef token exactly like consumes: if the produce already committed a journal row,
            // the re-drive is a no-op; if it never ran, it adds the yield lot now. A produce that cannot be
            // recorded is marked Failed (terminal) so it is not re-attempted on the next pass.
            foreach (var produceLine in pendingProduceLines)
            {
                // Same driver-owned mapping as the consume loop (plantry-dq16): re-drive the produce,
                // idempotent through the sourceLineRef token exactly like consumes. This loop owns only the
                // failure log below.
                var outcome = await lineDriver.DriveProduceAsync(
                    produceLine, cookEvent.Id.Value, cookEvent.CookedBy, ct);

                if (outcome.Status == CookProduceDriveStatus.Failed)
                    logger.LogWarning(
                        "Reconcile produce line {LineId} for cook {CookEventId} failed — product {ProductId} could not be stored.",
                        produceLine.Id.Value, cookEvent.Id.Value, produceLine.ProductId);

                reconciledCount++;
            }

            // Persist the status transitions for this CookEvent in one SaveChanges call.
            await cookEvents.SaveChangesAsync(ct);
        }

        if (reconciledCount > 0)
            logger.LogInformation(
                "ReconcilePendingCooks resolved {ReconciledCount} pending line(s).", reconciledCount);

        return new ReconcileResult(reconciledCount);
    }
}

/// <summary>
/// The result of a <see cref="ReconcilePendingCooks.ExecuteAsync"/> call.
/// </summary>
/// <param name="ReconciledLineCount">
/// The number of <see cref="CookConsumeLine"/> rows that were transitioned from Pending to
/// Applied or Shorted during this reconciliation pass. Zero when there was nothing to do.
/// </param>
public sealed record ReconcileResult(int ReconciledLineCount)
{
    public bool HadWork => ReconciledLineCount > 0;
}
