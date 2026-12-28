using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plantry.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IntakeStoreItemEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "effective_store_id",
                schema: "intake",
                table: "import_session",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "original_merchant_text",
                schema: "intake",
                table: "import_session",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "approved_per_case",
                schema: "intake",
                table: "import_line",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "item_identifier",
                schema: "intake",
                table: "import_line",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "observed_cases",
                schema: "intake",
                table: "import_line",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "observed_description",
                schema: "intake",
                table: "import_line",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "printed_per_case",
                schema: "intake",
                table: "import_line",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "store_item_approved",
                schema: "intake",
                table: "import_line",
                type: "boolean",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "effective_store_id",
                schema: "intake",
                table: "import_session");

            migrationBuilder.DropColumn(
                name: "original_merchant_text",
                schema: "intake",
                table: "import_session");

            migrationBuilder.DropColumn(
                name: "approved_per_case",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "item_identifier",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "observed_cases",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "observed_description",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "printed_per_case",
                schema: "intake",
                table: "import_line");

            migrationBuilder.DropColumn(
                name: "store_item_approved",
                schema: "intake",
                table: "import_line");
        }
    }
}
