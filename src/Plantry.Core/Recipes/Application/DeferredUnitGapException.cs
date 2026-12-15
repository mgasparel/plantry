namespace Plantry.Recipes.Application;

/// <summary>
/// Signals that an <see cref="IInventoryConsumer.ConsumeAsync"/> call could not decrement the pantry
/// because no <c>ProductConversion</c> bridged the ingredient unit to the product's stock unit
/// (Inventory surfaced <c>Catalog.UnresolvableConversion</c>) — plantry-qll2.6.
/// The cook defers this deduction. A <see cref="MissingStockException"/> records a terminal shortfall.
/// </summary>
public sealed class DeferredUnitGapException : Exception
{
    public DeferredUnitGapException(string message) : base(message) { }
}
