using Microsoft.EntityFrameworkCore;
using Plantry.Infrastructure;
using Plantry.Migrator;
using Xunit;

namespace Plantry.Tests.Integration.Infrastructure;

public sealed class MigrationTargetsConventionTests
{
    [Fact]
    public void Unified_target_owns_every_migration_and_matches_the_schemas_reset_by_Respawn()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var owners = Directory.EnumerateDirectories(src)
            .Where(dir => Directory.Exists(Path.Combine(dir, "Migrations"))
                && Directory.EnumerateFiles(Path.Combine(dir, "Migrations"), "*.cs", SearchOption.AllDirectories).Any())
            .Select(Path.GetFileName);

        var target = Assert.Single(MigrationTargets.All);
        Assert.Equal("Plantry.Infrastructure", Assert.Single(owners));
        Assert.Equal("Plantry.Infrastructure", target.MigrationsAssembly);
        using var db = Assert.IsType<PlantryDbContext>(target.CreateContext("Host=localhost"));
        Assert.Equal(new[] { "catalog", "deals", "housekeeping", "identity", "intake", "inventory",
            "meal_planning", "pricing", "recipes", "shopping" }, target.Schemas.Order(StringComparer.Ordinal));
        Assert.Equal(target.Schemas.Order(StringComparer.Ordinal),
            db.Model.GetRelationalModel().Tables.Select(table => table.Schema).Distinct().Order(StringComparer.Ordinal));
        Assert.NotEmpty(db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Plantry.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repo root (Plantry.sln).");
    }
}
