using System.IO.Compression;
using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Drumpilot.Data.Tests;

/// <summary>#218: the data of the old name moves to the Drumpilot folder once; #223: never while another program has it open.</summary>
public sealed class DataFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    private string Folder => Path.Combine(_dir, DataFolder.Name);
    private string OldFolder => Path.Combine(_dir, DataFolder.OldName);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private string Old(string file = "") => Path.Combine(OldFolder, DataFolder.OldDatabaseName + file);
    private string New(string file = "") => Path.Combine(Folder, DrumpilotDb.FileName + file);

    private void OldData()
    {
        Directory.CreateDirectory(Path.Combine(OldFolder, "media"));
        File.WriteAllText(Old(), "library");
        File.WriteAllText(Old("-wal"), "journal");
        File.WriteAllText(Old("-shm"), "index");
        File.WriteAllText(Path.Combine(OldFolder, "settings.json"), "{}");
    }

    // As SQLite opens a database: reading and writing, shared with other connections.
    private static FileStream OpenLikeSqlite(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

    [Fact]
    public void The_old_folder_and_database_move_once()
    {
        OldData();

        DataFolder.Default(_dir).ShouldBe(new DataLocation(Folder, New()));
        Directory.Exists(OldFolder).ShouldBeFalse();
        (File.ReadAllText(New()), File.ReadAllText(New("-wal"))).ShouldBe(("library", "journal")); // the journal stays with its database
        File.Exists(New("-shm")).ShouldBeFalse(); // only an index: SQLite rebuilds it
        File.Exists(Path.Combine(Folder, DataFolder.OldDatabaseName)).ShouldBeFalse();
        (File.Exists(Path.Combine(Folder, "settings.json")), Directory.Exists(Path.Combine(Folder, "media"))).ShouldBe((true, true));

        DataFolder.Default(_dir).ShouldBe(new DataLocation(Folder, New())); // nothing more to do
    }

    [Fact]
    public void An_existing_new_folder_is_kept_and_a_fresh_profile_gets_the_new_one()
    {
        DataFolder.Default(_dir).ShouldBe(new DataLocation(Folder, New())); // neither exists: the new folder (the app creates it)
        Directory.CreateDirectory(Folder);
        File.WriteAllText(New(), "new");
        OldData();

        DataFolder.Default(_dir).ShouldBe(new DataLocation(Folder, New()));
        File.ReadAllText(New()).ShouldBe("new");
        Directory.Exists(OldFolder).ShouldBeTrue(); // never merged into a library that already exists
    }

    [Fact]
    public void While_another_program_has_the_database_open_nothing_is_moved_or_copied() // #223
    {
        OldData();
        using (OpenLikeSqlite(Old("-wal"))) // an MCP server of the old version reads it
        {
            DataFolder.Default(_dir).ShouldBe(new DataLocation(OldFolder, Old())); // this run: the old folder and file
            Directory.Exists(Folder).ShouldBeFalse();
            Directory.GetFiles(OldFolder).Select(Path.GetFileName).Order()
                .ShouldBe([DataFolder.OldDatabaseName, DataFolder.OldDatabaseName + "-shm", DataFolder.OldDatabaseName + "-wal", "settings.json"]);
        }

        DataFolder.Default(_dir).ShouldBe(new DataLocation(Folder, New())); // the next start moves it all
        (File.ReadAllText(New()), File.ReadAllText(New("-wal"))).ShouldBe(("library", "journal"));
    }

    [Fact]
    public void In_a_folder_of_its_own_the_database_keeps_its_old_name_while_it_is_open() // #223, DRUMPILOT_DATA_DIR
    {
        OldData();
        using (OpenLikeSqlite(Old()))
            DataFolder.RenameOldDatabase(OldFolder).ShouldBe(Old());
        File.Exists(Path.Combine(OldFolder, DrumpilotDb.FileName)).ShouldBeFalse();

        DataFolder.RenameOldDatabase(OldFolder).ShouldBe(Path.Combine(OldFolder, DrumpilotDb.FileName));
        DataFolder.DatabaseIn(OldFolder).ShouldBe(Path.Combine(OldFolder, DrumpilotDb.FileName));
    }

    [Fact]
    public void A_reader_finds_the_library_where_it_is_and_moves_nothing() // #223: the MCP server
    {
        OldData();
        DataFolder.Find(_dir).ShouldBe(new DataLocation(OldFolder, Old()));
        Directory.Exists(Folder).ShouldBeFalse();

        DataFolder.Default(_dir);
        DataFolder.Find(_dir).ShouldBe(new DataLocation(Folder, New()));
    }

    [Fact]
    public void A_backup_from_before_the_rename_restores()
    {
        var data = Path.Combine(_dir, "data");
        var old = Path.Combine(_dir, "old");
        Directory.CreateDirectory(old);
        DrumpilotDb.Migrate(Path.Combine(old, DrumpilotDb.FileName));
        new LibraryRepository(Path.Combine(old, DrumpilotDb.FileName))
            .Add(new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique, 100);
        File.WriteAllText(Path.Combine(old, BackupArchive.SettingsName), "{}");
        var zip = Path.Combine(_dir, "old-backup.zip");
        BackupArchive.Create(old, zip, "0.1.14");
        SqliteConnection.ClearAllPools();
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Update)) // as a backup of 0.1.14 has it
        {
            var entry = archive.GetEntry(DrumpilotDb.FileName)!;
            var copy = archive.CreateEntry(DataFolder.OldDatabaseName);
            using (var from = entry.Open())
            using (var to = copy.Open())
                from.CopyTo(to);
            entry.Delete();
        }

        BackupArchive.Stage(zip, data);
        BackupArchive.ApplyPending(data).ShouldNotBeNull();
        new LibraryRepository(Path.Combine(data, DrumpilotDb.FileName)).List().Single().Title.ShouldBe("Groove");
    }

    [Fact]
    public void The_library_takes_the_new_name_for_the_built_in_book_and_the_apps_own_songs()
    {
        // A library of 0.1.14: the built-in book under its old key, a starter exercise and the editor's demo song by the old name.
        var path = Path.Combine(_dir, DrumpilotDb.FileName);
        Directory.CreateDirectory(_dir);
        using (var db = DrumpilotDb.Open(path))
        {
            db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().Last(m => !m.EndsWith("_RenameToDrumpilot", StringComparison.Ordinal)));
            db.Database.ExecuteSqlRaw("INSERT INTO Books (Key, Name, Version, Description, Author, IsBuiltIn, AddedAt) VALUES ('drumtrainer.starter', 'Starter', 4, '', 'DrumTrainer', 1, '2026-11-22T00:00:00+00:00')");
        }
        var library = new LibraryRepository(path);
        var demo = library.Add(new Song { Metadata = new SongMetadata("Rock Groove with Fill", "DrumTrainer"), Measures = [SampleSongs.Groove()] },
            LibraryItemType.Technique, 100);
        var starter = library.Add(new Song { Metadata = new SongMetadata("Quarter notes", "DrumTrainer"), Measures = [SampleSongs.Groove()] },
            LibraryItemType.Technique, 80, bundled: true, bookKey: "drumtrainer.starter");
        var own = library.Add(new Song { Metadata = new SongMetadata("Mine", "Someone"), Measures = [SampleSongs.Groove()] }, LibraryItemType.Song);

        DrumpilotDb.Migrate(path);

        new BookRepository(path).Find("drumpilot.starter").ShouldNotBeNull();
        library.Find(starter)!.BookKey.ShouldBe("drumpilot.starter");
        (library.Find(demo)!.Artist, library.Find(starter)!.Artist, library.Find(own)!.Artist).ShouldBe(("Drumpilot", "Drumpilot", "Someone"));
        library.Load(demo)!.Metadata.Artist.ShouldBe("Drumpilot"); // in the stored song too
    }
}
