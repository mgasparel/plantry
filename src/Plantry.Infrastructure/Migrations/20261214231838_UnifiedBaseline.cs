using Microsoft.EntityFrameworkCore.Migrations;

namespace Plantry.Infrastructure.Migrations;

/// <summary>Reproduce the deployed PostgreSQL schema, including objects that EF cannot scaffold.</summary>
public partial class UnifiedBaseline : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(UnifiedBaseline).Assembly.GetManifestResourceStream(
            "Plantry.Infrastructure.Migrations.Baseline.sql")
            ?? throw new InvalidOperationException("Missing embedded Plantry baseline.");
        using var reader = new StreamReader(stream);
        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a pre-consolidation backup to return to the legacy migration histories.");
}
