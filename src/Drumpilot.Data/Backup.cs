using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>What a backup holds (#88): its format, the app that made it, the database schema (the last migration) and when.</summary>
public sealed record BackupManifest(int Format, string AppVersion, string Schema, DateTimeOffset CreatedAt);

/// <summary>A backup that cannot be restored: not a Drumpilot backup, damaged, or made by a newer version.</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>
/// Backup and restore of everything (#88): one zip with a consistent snapshot of the database (SQLite online backup: library with the
/// original files, history, goals, courses, mapping and device profiles), the settings file, the media folder and a manifest.
/// A restore is staged and applied at the next start, before anything opens the database or the settings; the files it replaces are
/// kept next to them as <c>*.before-restore</c>, and the migrations bring an older schema up to date.
/// </summary>
public static class BackupArchive
{
    public const int Format = 1;
    public const string ManifestName = "manifest.json";
    public const string DatabaseName = DrumpilotDb.FileName;
    public const string SettingsName = "settings.json";
    public const string MediaFolder = "media";
    public const string PendingName = "restore-pending.zip";
    public const string KeptSuffix = ".before-restore";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Writes a backup of the data folder to <paramref name="zipPath"/> and returns its manifest.</summary>
    public static BackupManifest Create(string dataDirectory, string zipPath, string appVersion, TimeProvider? clock = null)
    {
        var databasePath = DataFolder.DatabaseIn(dataDirectory); // the old name for a run that could not move it yet (#223)
        var snapshot = Path.Combine(Path.GetTempPath(), "drumpilot-backup-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            // The online backup copies a consistent state even while the app writes.
            using (var source = new SqliteConnection($"Data Source={databasePath}"))
            using (var target = new SqliteConnection($"Data Source={snapshot};Pooling=False"))
            {
                source.Open();
                target.Open();
                source.BackupDatabase(target);
            }
            var manifest = new BackupManifest(Format, appVersion, SchemaOf(snapshot) ?? "", (clock ?? TimeProvider.System).GetUtcNow());
            var temp = zipPath + ".tmp";
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(snapshot, DatabaseName, CompressionLevel.Optimal);
                var settings = Path.Combine(dataDirectory, SettingsName);
                if (File.Exists(settings))
                    zip.CreateEntryFromFile(settings, SettingsName);
                var media = Path.Combine(dataDirectory, MediaFolder);
                if (Directory.Exists(media))
                    foreach (var file in Directory.EnumerateFiles(media, "*", SearchOption.AllDirectories))
                        zip.CreateEntryFromFile(file, MediaFolder + "/" + Path.GetRelativePath(media, file).Replace('\\', '/'));
                using var writer = new StreamWriter(zip.CreateEntry(ManifestName).Open());
                writer.Write(JsonSerializer.Serialize(manifest, Json));
            }
            File.Move(temp, zipPath, overwrite: true);
            return manifest;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(snapshot);
        }
    }

    /// <summary>Reads and checks a backup's manifest: a Drumpilot backup this version can restore (same or older schema).</summary>
    public static BackupManifest Check(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entry = zip.GetEntry(ManifestName) ?? throw new BackupException("No Drumpilot backup: the manifest is missing.");
            BackupManifest? manifest;
            using (var stream = entry.Open())
                manifest = JsonSerializer.Deserialize<BackupManifest>(stream, Json);
            if (manifest is null || (zip.GetEntry(DatabaseName) ?? zip.GetEntry(DataFolder.OldDatabaseName)) is null) // #218: older backups
                throw new BackupException("No Drumpilot backup: the database is missing.");
            if (manifest.Format > Format)
                throw new BackupException($"The backup was made by a newer Drumpilot ({manifest.AppVersion}).");
            if (manifest.Schema.Length > 0 && !KnownMigrations().Contains(manifest.Schema))
                throw new BackupException($"The backup was made by a newer Drumpilot ({manifest.AppVersion}): its database is not known here.");
            return manifest;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException)
        {
            throw new BackupException("The file is not a Drumpilot backup or is damaged: " + e.Message);
        }
    }

    /// <summary>Checks a backup and stages it for the next start (<see cref="ApplyPending"/>).</summary>
    public static BackupManifest Stage(string zipPath, string dataDirectory)
    {
        var manifest = Check(zipPath);
        Directory.CreateDirectory(dataDirectory);
        File.Copy(zipPath, Path.Combine(dataDirectory, PendingName), overwrite: true);
        return manifest;
    }

    /// <summary>
    /// At start, before the database or settings are opened: applies a staged backup. Returns its manifest, or null when none was
    /// staged. A backup that fails its checks is dropped and the data stays as it was (the exception says why).
    /// </summary>
    public static BackupManifest? ApplyPending(string dataDirectory)
    {
        var pending = Path.Combine(dataDirectory, PendingName);
        if (!File.Exists(pending))
            return null;
        var unpacked = Path.Combine(dataDirectory, "restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            var manifest = Check(pending);
            ZipFile.ExtractToDirectory(pending, unpacked);
            SqliteConnection.ClearAllPools();
            var database = Path.Combine(unpacked, DatabaseName);
            if (!File.Exists(database))
                database = Path.Combine(unpacked, DataFolder.OldDatabaseName); // a backup from before the rename (#218)
            Replace(database, Path.Combine(dataDirectory, DatabaseName));
            foreach (var journal in new[] { "-wal", "-shm", "-journal" })
                File.Delete(Path.Combine(dataDirectory, DatabaseName + journal));
            Replace(Path.Combine(unpacked, SettingsName), Path.Combine(dataDirectory, SettingsName));
            var media = Path.Combine(dataDirectory, MediaFolder);
            var keptMedia = media + KeptSuffix;
            if (Directory.Exists(keptMedia))
                Directory.Delete(keptMedia, recursive: true);
            if (Directory.Exists(media))
                Directory.Move(media, keptMedia);
            if (Directory.Exists(Path.Combine(unpacked, MediaFolder)))
                Directory.Move(Path.Combine(unpacked, MediaFolder), media);
            DrumpilotDb.Migrate(Path.Combine(dataDirectory, DatabaseName)); // an older schema is brought up to date
            return manifest;
        }
        finally
        {
            File.Delete(pending);
            if (Directory.Exists(unpacked))
                Directory.Delete(unpacked, recursive: true);
            SqliteConnection.ClearAllPools();
        }
    }

    // The current file is kept as *.before-restore; a file the backup does not have stays as it is.
    private static void Replace(string restored, string current)
    {
        if (!File.Exists(restored))
            return;
        if (File.Exists(current))
            File.Move(current, current + KeptSuffix, overwrite: true);
        if (File.Exists(restored))
            File.Move(restored, current);
    }

    private static string? SchemaOf(string databasePath)
    {
        using var db = DrumpilotDb.Open(databasePath + ";Pooling=False");
        return db.Database.GetAppliedMigrations().LastOrDefault();
    }

    private static HashSet<string> KnownMigrations()
    {
        using var db = DrumpilotDb.Open(Path.Combine(Path.GetTempPath(), "drumpilot-schema-check.db"));
        return db.Database.GetMigrations().ToHashSet();
    }
}
