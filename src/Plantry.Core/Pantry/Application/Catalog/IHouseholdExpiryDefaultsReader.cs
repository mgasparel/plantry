namespace Plantry.Pantry.Application;

public interface IHouseholdExpiryDefaultsReader
{
    /// <summary>
    /// The current household's after-freezing/after-thawing due-days defaults. Falls back to the
    /// aggregate defaults (90/3) when there is no household in context or no persisted row yet,
    /// matching <c>Household</c>'s own property defaults.
    /// </summary>
    Task<(int AfterFreezing, int AfterThawing)> GetDefaultsAsync(CancellationToken ct = default);
}
