namespace Drumpilot.Data;

/// <summary>Where the library is: the data folder and its database file.</summary>
public sealed record DataLocation(string Folder, string Database);

/// <summary>
/// Where Drumpilot keeps its data (#218): <c>%LOCALAPPDATA%\Drumpilot</c> with <c>drumpilot.db</c>. Versions before 0.1.15 used another
/// name for both; the app's first start after the update moves them (<see cref="Default"/>).
/// <para>
/// #223: the move only happens while no other program has the old database open (an MCP server of the old version, a second app).
/// Otherwise nothing is changed: the app uses the old folder and file for this run and moves them at a later start. Nothing is ever
/// copied: a SQLite database must not be split from its journal while another program writes or reads it.
/// </para>
/// </summary>
public static class DataFolder
{
    public const string Name = "Drumpilot";

    /// <summary>The names before the rename (0.1.14.2 and earlier), only to find and move their data.</summary>
    public const string OldName = "DrumTrainer";
    public const string OldDatabaseName = "drumtrainer.db";

    /// <summary>The database and the journal files that belong to it; the "-shm" index is rebuilt by SQLite when missing.</summary>
    private static readonly string[] Files = ["", "-wal", "-shm"];

    /// <summary>The app's data under <paramref name="localAppData"/>, with the data of the old name moved there when that is safe.</summary>
    public static DataLocation Default(string localAppData) => Resolve(Path.Combine(localAppData, Name), Path.Combine(localAppData, OldName));

    /// <summary>Where the library is now, without changing anything (for readers such as the MCP server).</summary>
    public static DataLocation Find(string localAppData)
    {
        var folder = Path.Combine(localAppData, Name);
        var oldFolder = Path.Combine(localAppData, OldName);
        var used = !Directory.Exists(folder) && Directory.Exists(oldFolder) ? oldFolder : folder;
        return new DataLocation(used, DatabaseIn(used));
    }

    /// <summary>The database file in <paramref name="folder"/>: <c>drumpilot.db</c>, or the old name while only that one exists.</summary>
    public static string DatabaseIn(string folder)
    {
        var current = Path.Combine(folder, DrumpilotDb.FileName);
        var old = Path.Combine(folder, OldDatabaseName);
        return File.Exists(current) || !File.Exists(old) ? current : old;
    }

    /// <summary>
    /// <paramref name="folder"/>, after moving <paramref name="oldFolder"/> there when it exists, the new one does not, and nothing
    /// holds its files open; else the old folder, unchanged. The database inside gets its new name the same way.
    /// </summary>
    public static DataLocation Resolve(string folder, string oldFolder)
    {
        var used = folder;
        if (!Directory.Exists(folder) && Directory.Exists(oldFolder))
        {
            if (InUse(oldFolder))
                used = oldFolder;
            else
            {
                try
                {
                    Directory.Move(oldFolder, folder);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    used = oldFolder; // opened in the meantime: moved at a later start
                }
            }
        }
        return new DataLocation(used, RenameOldDatabase(used));
    }

    /// <summary>
    /// The database to use in <paramref name="folder"/>: a database of the old name becomes <see cref="DrumpilotDb.FileName"/>, with its
    /// journal, when nothing holds it open; else it keeps its name for this run.
    /// </summary>
    public static string RenameOldDatabase(string folder)
    {
        var old = Path.Combine(folder, OldDatabaseName);
        var current = Path.Combine(folder, DrumpilotDb.FileName);
        if (!File.Exists(old) || File.Exists(current))
            return DatabaseIn(folder);
        if (InUse(folder))
            return old;
        try
        {
            if (File.Exists(old + "-shm"))
                File.Delete(old + "-shm"); // only an index of the journal; SQLite rebuilds it
            if (File.Exists(old + "-wal"))
                File.Move(old + "-wal", current + "-wal"); // the journal goes first, so the database is never without it
            File.Move(old, current);
            return current;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(old) && File.Exists(current + "-wal") && !File.Exists(old + "-wal"))
                File.Move(current + "-wal", old + "-wal"); // the database stayed: its journal goes back to it
            return old;
        }
    }

    /// <summary>Another program has a database file of either name in <paramref name="folder"/> open.</summary>
    private static bool InUse(string folder) =>
        new[] { OldDatabaseName, DrumpilotDb.FileName }
            .SelectMany(name => Files.Select(file => Path.Combine(folder, name + file)))
            .Where(File.Exists)
            .Any(Locked);

    private static bool Locked(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
