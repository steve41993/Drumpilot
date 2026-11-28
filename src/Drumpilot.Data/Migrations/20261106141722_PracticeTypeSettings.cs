using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class PracticeTypeSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "PassAccuracy",
                table: "LibraryItems",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PassMaxMissed",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PassRuns",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Strictness",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PassAccuracy",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "PassMaxMissed",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "PassRuns",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "Strictness",
                table: "LibraryItems");
        }
    }
}
