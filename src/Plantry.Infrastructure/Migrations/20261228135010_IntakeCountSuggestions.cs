using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plantry.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IntakeCountSuggestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "association_flagged",
                schema: "intake",
                table: "import_line",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "count_corrected",
                schema: "intake",
                table: "import_line",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "count_suggestion",
                schema: "intake",
                table: "import_line",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "association_flagged",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "count_corrected",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "count_suggestion",
                schema: "intake",
                table: "import_line");
        }
    }
}
