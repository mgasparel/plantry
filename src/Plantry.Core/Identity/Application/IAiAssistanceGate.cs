namespace Plantry.Identity.Application;

public interface IAiAssistanceGate
{
    /// <summary>
    /// True when the current household has assistive AI enabled. Fails open to <c>true</c> (the
    /// assistive class is opt-out, not opt-in) when there is no household in context or no persisted
    /// household row yet.
    /// </summary>
    Task<bool> IsEnabledAsync(CancellationToken ct = default);
}
