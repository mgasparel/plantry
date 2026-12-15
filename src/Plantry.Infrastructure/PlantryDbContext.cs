using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Plantry.Identity.Infrastructure;

namespace Plantry.Infrastructure;

/// <summary>
/// Shared by Identity and all domain repositories in a request. The tenant belongs to this
/// instance so EF parameterizes the filters even when the model is reused across households.
/// </summary>
public sealed partial class PlantryDbContext(DbContextOptions<PlantryDbContext> options)
    : IdentityDbContext<AppUser>(options)
{
    private Guid _householdId;
    internal Guid CurrentHouseholdId => _householdId;
    public void SetHouseholdId(Guid id) => _householdId = id;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        // Framework Identity tables use the default. Domain mappings always name their schema.
        builder.HasDefaultSchema("identity");
        ConfigurePantry(builder);
        ConfigureMarket(builder);
        ConfigureRecipes(builder);
        ConfigurePlanning(builder);
        ConfigureIntake(builder);
        ConfigureHousekeeping(builder);
        ConfigureIdentity(builder);
    }
}
