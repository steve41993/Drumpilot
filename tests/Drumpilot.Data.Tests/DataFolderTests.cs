using System.IO.Compression;
using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Drumpilot.Data.Tests;

/// <summary>#218: the data of the old name moves to the Drumpilot folder once; nothing is lost while files are in use.</summary>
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

    private void OldData()
    {
        Directory.CreateDirectory(Path.Combine(OldFolder, "media"));
        File.WriteAllText(Path.Combine(OldFolder, DataFolder.OldDatabaseName), "library");
        File.WriteAllText(Path.Combine(OldFolder, DataFolder.OldDatabaseName + "-wal"), "journal");
        File.WriteAllText(Path.Combine(OldFolder, "settings.json"), "{}");
    }

    [Fact]
    public void The_old_folder_and_database_move_once()
    {
        OldData();

        DataFolder.Default(_dir).ShouldBe(Folder);
        Directory.Exists(OldFolder).ShouldBeFalse();
        File.ReadAllText(Path.Combine(Folder, DrumpilotDb.FileName)).ShouldBe("library");
        File.ReadAllText(Path.Combine(Folder, DrumpilotDb.FileName + "-wal")).ShouldBe("journal");
        File.Exists(Path.Combine(Folder, DataFolder.OldDatabaseName)).ShouldBeFalse();
        (File.Exists(Path.Combine(Folder, "settings.json")), Directory.Exists(Path.Combine(Folder, "media"))).ShouldBe((true, true));

        DataFolder.Default(_dir).ShouldBe(Folder); // nothing more to do
    }

    [Fact]
    public void An_existing_new_folder_is_kept_and_a_fresh_profile_gets_the_new_one()
    {
        DataFolder.Default(_dir).ShouldBe(Folder); // neither exists: the new folder (the app creates it)
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, DrumpilotDb.FileName), "new");
        OldData();

        DataFolder.Default(_dir).ShouldBe(Folder);
        File.ReadAllText(Path.Combine(Folder, DrumpilotDb.FileName)).ShouldBe("new");
        Directory.Exists(OldFolder).ShouldBeTrue(); // never merged into a library that already exists
    }

    [Fact]
    public void While_the_old_folder_is_in_use_it_stays_in_use_and_the_database_is_copied()
    {
        OldData();
        using (File.Open(Path.Combine(OldFolder, DataFolder.OldDatabaseName), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            DataFolder.Default(_dir).ShouldBe(OldFolder); // an old MCP server still reads it
            File.ReadAllText(Path.Combine(OldFolder, DrumpilotDb.FileName)).ShouldBe("library");
        }

        DataFolder.Default(_dir).ShouldBe(Folder); // the next start moves it
        File.ReadAllText(Path.Combine(Folder, DrumpilotDb.FileName)).ShouldBe("library");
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
