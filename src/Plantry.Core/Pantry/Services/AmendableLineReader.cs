using Plantry.Intake.Domain;
using Plantry.Pantry.Application;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Tenancy;

namespace Plantry.Pantry.Services;

public sealed class AmendableLineReader(
    IImportSessionRepository sessions,
    ITenantContext tenant)
{
    public Task<IReadOnlyDictionary<Guid, Guid>> ResolveAsync(
        IReadOnlyList<Guid> stockEntryIds, CancellationToken ct = default)
    {
        if (stockEntryIds.Count == 0 || tenant.HouseholdId is not { } hid)
            return Task.FromResult<IReadOnlyDictionary<Guid, Guid>>(new Dictionary<Guid, Guid>());

        return sessions.FindCommittedLineIdsByJournalIdsAsync(HouseholdId.From(hid), stockEntryIds, ct);
    }
}
