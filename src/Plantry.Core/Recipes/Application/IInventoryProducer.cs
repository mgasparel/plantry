namespace Plantry.Recipes.Application;

public interface IInventoryProducer
{
    /// <summary>
    /// Adds <paramref name="quantity"/> of <paramref name="unitId"/> as a new lot of
    /// <paramref name="productId"/> to the pantry, stamping the journal row with
    /// <paramref name="reason"/>, <paramref name="userId"/>, and <paramref name="cookEventId"/> as the
    /// source reference, and materialising the lot with <paramref name="expiryDate"/> (null for none).
    /// The lot's storage location is resolved by the adapter (Recipes has no location concept).
    ///
    /// <paramref name="sourceLineRef"/> is the per-produce-operation idempotency token: the
    /// <c>CookProduceLine.Id</c> (a per-cook-unique <see cref="Guid"/>). The Inventory add short-circuits
    /// to a no-op when a journal row already carries the (<paramref name="cookEventId"/>,
    /// <paramref name="sourceLineRef"/>) pair, so a re-driven produce (reconciliation after an interrupted
    /// cook) never adds the lot twice — the produce counterpart to the consume idempotency guarantee
    /// (plantry-292a / plantry-fks).
    ///
    /// Throws <see cref="YieldRejectedException"/> when the add cannot be recorded (the product does not
    /// exist, cannot hold stock, or no storage location is available) — the cook flow records the produce
    /// line <c>Failed</c> and proceeds.
    /// </summary>
    Task ProduceAsync(
        Guid productId,
        decimal quantity,
        Guid unitId,
        DateOnly? expiryDate,
        ProduceReason reason,
        Guid cookEventId,
        Guid userId,
        Guid sourceLineRef,
        CancellationToken ct = default);
}

/// <summary>
/// The why-axis exposed to the Recipes context for produces — deliberately narrow (only the produce
/// reason that makes sense here). Mapped to Inventory's addition reason inside the adapter.
/// </summary>
public enum ProduceReason
{
    /// <summary>Yield stored while cooking a recipe (leftovers / batch prep).</summary>
    Recipe,
}

/// <summary>The chosen leftovers product or location is unavailable.</summary>
public sealed class YieldRejectedException(string message) : InvalidOperationException(message);
