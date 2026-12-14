using Plantry.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Plantry.Pantry.Domain;
using Plantry.SharedKernel;

namespace Plantry.Pantry.Infrastructure;

/// <summary>
/// EF-backed <see cref="IHouseholdInventorySettingsRepository"/> over <see cref="PlantryDbContext"/>.
/// The context's per-household query filter plus the table's RLS policy scope every read to the
/// tenant (defence-in-depth, ADR-008).
/// </summary>
public sealed class HouseholdInventorySettingsRepository(PlantryDbContext db)
    : IHouseholdInventorySettingsRepository
{
    public Task<HouseholdInventorySettings?> FindByHouseholdAsync(
        HouseholdId householdId, CancellationToken ct = default) =>
        db.HouseholdInventorySettings
            .FirstOrDefaultAsync(s => s.HouseholdId == householdId, ct);

    public async Task AddAsync(HouseholdInventorySettings settings, CancellationToken ct = default) =>
        await db.HouseholdInventorySettings.AddAsync(settings, ct);

    public Task SaveChangesAsync(CancellationToken ct = default) =>
        db.SaveChangesAsync(ct);
}
