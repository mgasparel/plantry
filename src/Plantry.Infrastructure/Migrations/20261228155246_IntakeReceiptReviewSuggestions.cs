using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Plantry.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class IntakeReceiptReviewSuggestions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "review_token",
                schema: "intake",
                table: "import_session",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "receipt_match",
                schema: "intake",
                table: "import_line",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "review_token",
                schema: "intake",
                table: "import_session");

            migrationBuilder.DropColumn(
                name: "receipt_match",
                schema: "intake",
                table: "import_line");
        }
    }
}
