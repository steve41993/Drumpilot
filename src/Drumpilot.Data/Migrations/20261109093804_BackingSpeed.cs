using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class BackingSpeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "BackingSpeed",
                table: "LibraryItems",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BackingSpeed",
                table: "LibraryItems");
        }
    }
}
