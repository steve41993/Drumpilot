using System.IO.Compression;
using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Drumpilot.Data.Tests;

/// <summary>#88: backup into one zip, restore at the next start.</summary>
public sealed class BackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    private string Data => Path.Combine(_dir, "data");
    private string DbPath => Path.Combine(Data, DrumpilotDb.FileName);
    private string Zip => Path.Combine(_dir, "backup.zip");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static Song Groove(string title) => new() { Metadata = new SongMetadata(title), Measures = [SampleSongs.Groove()] };

    [Fact]
    public void A_backup_restores_library_settings_and_media_and_keeps_what_it_replaced()
    {
        DrumpilotDb.Migrate(DbPath);
        var library = new LibraryRepository(DbPath);
        var id = library.Add(Groove("Groove"), LibraryItemType.Technique, 100, new ImportSource("groove.gp5", "gp5", [1, 2, 3], "hash"));
        new GoalRepository(DbPath).Add(GoalKind.DailyMinutes, 30);
        File.WriteAllText(Path.Combine(Data, BackupArchive.SettingsName), "{\"theme\":\"dark\"}");
        Directory.CreateDirectory(Path.Combine(Data, "media", "tracks"));
        File.WriteAllText(Path.Combine(Data, "media", "tracks", "song.wav"), "audio");

        var manifest = BackupArchive.Create(Data, Zip, "1.2.3");
        using (var db = DrumpilotDb.Open(DbPath))
            manifest.Schema.ShouldBe(db.Database.GetMigrations().Last()); // the newest schema
        using (var zip = ZipFile.OpenRead(Zip))
            zip.Entries.Select(e => e.FullName).ShouldBe(["drumpilot.db", "settings.json", "media/tracks/song.wav", "manifest.json"], ignoreOrder: true);

        // Later: the item is gone, the settings changed, new media.
        library.Delete(id);
        File.WriteAllText(Path.Combine(Data, BackupArchive.SettingsName), "{\"theme\":\"light\"}");
        File.WriteAllText(Path.Combine(Data, "media", "new.wav"), "new");

        BackupArchive.Stage(Zip, Data).AppVersion.ShouldBe("1.2.3");
        BackupArchive.ApplyPending(Data).ShouldNotBeNull();
        BackupArchive.ApplyPending(Data).ShouldBeNull(); // applied once

        library.Find(id)!.Title.ShouldBe("Groove");
        new GoalRepository(DbPath).List().Count.ShouldBe(1);
        File.ReadAllText(Path.Combine(Data, BackupArchive.SettingsName)).ShouldContain("dark");
        File.Exists(Path.Combine(Data, "media", "tracks", "song.wav")).ShouldBeTrue();
        File.Exists(Path.Combine(Data, "media", "new.wav")).ShouldBeFalse();
        File.Exists(Path.Combine(Data, "media.before-restore", "new.wav")).ShouldBeTrue();
        File.ReadAllText(Path.Combine(Data, "settings.json.before-restore")).ShouldContain("light");
        File.Exists(DbPath + ".before-restore").ShouldBeTrue();
    }

    [Fact]
    public void An_older_schema_is_migrated_on_restore()
    {
        // A database of the first version (M4), backed up, restored into today's app.
        Directory.CreateDirectory(Data);
        using (var db = DrumpilotDb.Open(DbPath))
            db.GetService<IMigrator>().Migrate(db.Database.GetMigrations().First());
        var manifest = BackupArchive.Create(Data, Zip, "0.4");
        manifest.Schema.ShouldEndWith("_InitialLibrary");
        BackupArchive.Stage(Zip, Data);
        BackupArchive.ApplyPending(Data);
        using var migrated = DrumpilotDb.Open(DbPath);
        migrated.Database.GetPendingMigrations().ShouldBeEmpty();
        migrated.Goals.Count().ShouldBe(0); // a table of today's schema
    }

    [Fact]
    public void A_backup_of_a_newer_version_or_another_file_is_refused()
    {
        DrumpilotDb.Migrate(DbPath);
        BackupArchive.Create(Data, Zip, "1.0");
        using (var zip = ZipFile.Open(Zip, ZipArchiveMode.Update))
        {
            zip.GetEntry(BackupArchive.ManifestName)!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(BackupArchive.ManifestName).Open());
            writer.Write("{\"format\":1,\"appVersion\":\"9.0\",\"schema\":\"20990101000000_Future\",\"createdAt\":\"2099-01-01T00:00:00+00:00\"}");
        }
        Should.Throw<BackupException>(() => BackupArchive.Stage(Zip, Data)).Message.ShouldContain("newer Drumpilot (9.0)");
        File.Exists(Path.Combine(Data, BackupArchive.PendingName)).ShouldBeFalse();

        var notAZip = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(notAZip, "hello");
        Should.Throw<BackupException>(() => BackupArchive.Check(notAZip));
    }
}
