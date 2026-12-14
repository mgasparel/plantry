using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Plantry.Infrastructure;

public sealed class PlantryDbContextFactory : IDesignTimeDbContextFactory<PlantryDbContext>
{
    public PlantryDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PlantryDbContext>().UseNpgsql().Options);
}
