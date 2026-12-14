using Plantry.Pantry.Application;
using Plantry.Identity.Application;

namespace Plantry.Pantry.Services;

public sealed class HouseholdExpiryDefaultsAccessor(IHouseholdExpiryDefaults source) : IHouseholdExpiryDefaultsReader
{
    private (int AfterFreezing, int AfterThawing)? _cached;

    public Task<(int AfterFreezing, int AfterThawing)> GetDefaultsAsync(CancellationToken ct = default) =>
        GetAsync(ct).AsTask();

    /// <summary>
    /// The current household's (after-freezing, after-thawing) due-days defaults, resolved once per
    /// request and cached. Falls back to <see cref="HouseholdExpiryDefaultsService.DefaultAfterFreezing"/>/
    /// <see cref="HouseholdExpiryDefaultsService.DefaultAfterThawing"/> (90/3) via the underlying service
    /// when there is no household in context or no persisted row.
    /// </summary>
    public async ValueTask<(int AfterFreezing, int AfterThawing)> GetAsync(CancellationToken ct = default) =>
        _cached ??= await source.GetAsync(ct);
}
