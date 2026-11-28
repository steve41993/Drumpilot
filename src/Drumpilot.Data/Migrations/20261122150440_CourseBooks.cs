using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class CourseBooks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BookKey",
                table: "LibraryItems",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            // Bundled exercises from before books (#143) all came with the starter courses: the built-in book.
            migrationBuilder.Sql("UPDATE LibraryItems SET BookKey = 'drumtrainer.starter' WHERE IsBundled = 1");

            migrationBuilder.AddColumn<int>(
                name: "BookId",
                table: "Courses",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Books",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Key = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Author = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IsBuiltIn = table.Column<bool>(type: "INTEGER", nullable: false),
                    AddedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Books", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Courses_BookId",
                table: "Courses",
                column: "BookId");

            migrationBuilder.CreateIndex(
                name: "IX_Books_Key",
                table: "Books",
                column: "Key",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Courses_Books_BookId",
                table: "Courses",
                column: "BookId",
                principalTable: "Books",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Courses_Books_BookId",
                table: "Courses");

            migrationBuilder.DropTable(
                name: "Books");

            migrationBuilder.DropIndex(
                name: "IX_Courses_BookId",
                table: "Courses");

            migrationBuilder.DropColumn(
                name: "BookKey",
                table: "LibraryItems");

            migrationBuilder.DropColumn(
                name: "BookId",
                table: "Courses");
        }
    }
}
