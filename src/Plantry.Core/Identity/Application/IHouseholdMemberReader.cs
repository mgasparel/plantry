namespace Plantry.Identity.Application;

public interface IHouseholdMemberReader
{
    /// <summary>
    /// Returns all members of the signed-in household, ordered by display name.
    /// </summary>
    Task<IReadOnlyList<HouseholdMember>> ListMembersAsync(CancellationToken ct = default);
}

/// <summary>Display facts for a household member in the preferences tab strip.</summary>
public sealed record HouseholdMember(Guid UserId, string DisplayName, string Initials);
