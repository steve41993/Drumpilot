using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <inheritdoc />
    public partial class CleanTempoHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CleanTempos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    LibraryItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    Bpm = table.Column<double>(type: "REAL", nullable: false),
                    At = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanTempos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CleanTempos_LibraryItems_LibraryItemId",
                        column: x => x.LibraryItemId,
                        principalTable: "LibraryItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CleanTempos_LibraryItemId_At",
                table: "CleanTempos",
                columns: new[] { "LibraryItemId", "At" });

            // The best clean tempo reached so far is where each item's history starts (#60).
            migrationBuilder.Sql(
                "INSERT INTO CleanTempos (LibraryItemId, Bpm, At) SELECT Id, BestCleanBpm, COALESCE(BestCleanAt, UpdatedAt) FROM LibraryItems WHERE BestCleanBpm IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CleanTempos");
        }
    }
}
