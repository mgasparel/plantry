using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plantry.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IntakeMeasuredQuantityEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "quantity_entered",
                schema: "intake",
                table: "import_line",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "receipt_weight_unit_id",
                schema: "intake",
                table: "import_line",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "quantity_entered",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "receipt_weight_unit_id",
                schema: "intake",
                table: "import_line");
        }
    }
}
