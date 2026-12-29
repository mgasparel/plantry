using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plantry.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseReviewBreakdown : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE intake.import_line DROP CONSTRAINT import_line_stock_restriction_check;
                ALTER TABLE intake.import_line ADD CONSTRAINT import_line_stock_restriction_check
                    CHECK (stock_restriction IN ('UnprovenPurchase','UnprovenConversion','LegacyCorrection','MultipleLots'));
                """);

            migrationBuilder.AddColumn<string>(
                name: "manual_submission",
                schema: "intake",
                table: "import_session",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchase_breakdown",
                schema: "intake",
                table: "import_line",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE intake.import_line DROP CONSTRAINT import_line_stock_restriction_check;
                ALTER TABLE intake.import_line ADD CONSTRAINT import_line_stock_restriction_check
                    CHECK (stock_restriction IN ('UnprovenPurchase','UnprovenConversion','LegacyCorrection'));
                """);

            migrationBuilder.DropColumn(
                name: "manual_submission",
                schema: "intake",
                table: "import_session");

            migrationBuilder.DropColumn(
                name: "purchase_breakdown",
                schema: "intake",
                table: "import_line");
        }
    }
}
