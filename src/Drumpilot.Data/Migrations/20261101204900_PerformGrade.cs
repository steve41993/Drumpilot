using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class PerformGrade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BestGrade",
                table: "LibraryItems",
                type: "TEXT",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "BestGradeAt",
                table: "LibraryItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "BestGradeScore",
                table: "LibraryItems",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BestGrade",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "BestGradeAt",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "BestGradeScore",
                table: "LibraryItems");
        }
    }
}
