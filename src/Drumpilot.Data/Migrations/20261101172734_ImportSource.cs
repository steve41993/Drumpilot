using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class ImportSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceFileName",
                table: "LibraryItems",
                type: "TEXT",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceHash",
                table: "LibraryItems",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_LibraryItems_SourceHash",
                table: "LibraryItems",
                column: "SourceHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LibraryItems_SourceHash",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "SourceFileName",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "SourceHash",
                table: "LibraryItems");
        }
    }
}
