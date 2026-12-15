namespace Plantry.Identity.Application;

public interface IHouseholdDirectory
{
    Task<IReadOnlyList<HouseholdUser>> ListMembersAsync(CancellationToken ct = default);
}

/// <summary>
/// A single member of the current household, as raw Identity facts. <see cref="UserId"/> is the raw
/// Identity user id string (the caller performs any Guid parsing / presentation mapping it needs).
/// </summary>
public sealed record HouseholdUser(string UserId, string DisplayName);
