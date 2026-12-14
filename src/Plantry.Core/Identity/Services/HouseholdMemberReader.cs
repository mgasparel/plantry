using Plantry.Identity.Application;

namespace Plantry.Identity.Services;

public sealed class HouseholdMemberReader(
    IHouseholdDirectory directory) : IHouseholdMemberReader
{
    public async Task<IReadOnlyList<HouseholdMember>> ListMembersAsync(CancellationToken ct = default)
    {
        var members = await directory.ListMembersAsync(ct);

        return members.Select(m => new HouseholdMember(
            Guid.Parse(m.UserId),
            m.DisplayName,
            HouseholdMemberDisplay.Initials(m.DisplayName)
        )).ToList();
    }
}
