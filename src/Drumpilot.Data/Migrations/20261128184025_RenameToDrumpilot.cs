using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Drumpilot.Data.Migrations
{
    /// <summary>
    /// #218: the app's new name in the library. The built-in book's key, and the artist of the songs the app wrote itself (the starter
    /// exercises, the editor's demo song). The starter book's content version 5 then brings its new title and texts; the progress stays.
    /// </summary>
    public partial class RenameToDrumpilot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE Books SET Key = 'drumpilot.starter' WHERE Key = 'drumtrainer.starter'");
            migrationBuilder.Sql("UPDATE LibraryItems SET BookKey = 'drumpilot.starter' WHERE BookKey = 'drumtrainer.starter'");
            migrationBuilder.Sql("""
                UPDATE LibraryItems SET Artist = 'Drumpilot', SongJson = replace(SongJson, '"artist":"DrumTrainer"', '"artist":"Drumpilot"')
                WHERE Artist = 'DrumTrainer'
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE Books SET Key = 'drumtrainer.starter' WHERE Key = 'drumpilot.starter'");
            migrationBuilder.Sql("UPDATE LibraryItems SET BookKey = 'drumtrainer.starter' WHERE BookKey = 'drumpilot.starter'");
        }
    }
}
