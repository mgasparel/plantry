using Microsoft.EntityFrameworkCore;
using Plantry.Infrastructure;

namespace Plantry.Migrator;

public sealed record MigrationTarget(
    string MigrationsAssembly,
    IReadOnlyList<string> Schemas,
    string DisplayName,
    Func<string, DbContext> CreateContext);

/// <summary>Used by both the owner Migrator and integration database setup and reset.</summary>
public static class MigrationTargets
{
    public static readonly IReadOnlyList<MigrationTarget> All =
    [
        new(typeof(PlantryDbContext).Assembly.GetName().Name!,
            ["identity", "catalog", "inventory", "pricing", "deals", "intake",
             "recipes", "shopping", "meal_planning", "housekeeping"],
            nameof(PlantryDbContext),
            connection => new PlantryDbContext(new DbContextOptionsBuilder<PlantryDbContext>()
                .UseNpgsql(connection).Options))
    ];
}
