namespace Plantry.Intake.Application;

public interface IEnsurePurchaseStorePort
{
    /// <summary>Ensures a <c>catalog.store</c> exists for the (non-blank) merchant name and returns its id.</summary>
    Task<Guid> EnsureAsync(string merchantName, CancellationToken ct = default);
}
