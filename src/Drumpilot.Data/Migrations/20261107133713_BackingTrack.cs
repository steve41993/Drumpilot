using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class BackingTrack : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BackingFile",
                table: "LibraryItems",
                type: "TEXT",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BackingName",
                table: "LibraryItems",
                type: "TEXT",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "BackingOffsetMs",
                table: "LibraryItems",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BackingFile",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "BackingName",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "BackingOffsetMs",
                table: "LibraryItems");
        }
    }
}
