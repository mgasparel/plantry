namespace Plantry.Identity.Application;

public interface IHouseholdExpiryDefaults
{
    /// <summary>
    /// The current household's (after-freezing, after-thawing) due-days defaults. Returns the
    /// <see cref="HouseholdExpiryDefaultsService"/> fallback (90, 3) when there is no household in
    /// context or no persisted household row yet.
    /// </summary>
    Task<(int AfterFreezing, int AfterThawing)> GetAsync(CancellationToken ct = default);
}
