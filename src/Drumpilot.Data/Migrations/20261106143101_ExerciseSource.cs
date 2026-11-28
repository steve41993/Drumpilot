using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class ExerciseSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SourceFirstBar",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceItemId",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceLastBar",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SourceFirstBar",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "SourceItemId",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "SourceLastBar",
                table: "LibraryItems");
        }
    }
}
