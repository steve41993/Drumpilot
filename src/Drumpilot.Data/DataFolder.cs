namespace Drumpilot.Data;

/// <summary>
/// Where Drumpilot keeps its data (#218): <c>%LOCALAPPDATA%\Drumpilot</c>. Versions before 0.1.15 used another name for the folder and
/// the database; the first start of the app or the MCP server after the update moves them here. While another program still holds
/// the old files open (an MCP server of the old version, say), the old folder stays in use for that run and the database is copied,
/// never left behind: the library never comes up empty.
/// </summary>
public static class DataFolder
{
    public const string Name = "Drumpilot";

    /// <summary>The names before the rename (0.1.14.2 and earlier), only to move their data.</summary>
    public const string OldName = "DrumTrainer";
    public const string OldDatabaseName = "drumtrainer.db";

    private static readonly string[] Journals = ["", "-wal", "-shm"];

    /// <summary>The data folder under <paramref name="localAppData"/>, with the data of the old name moved into it.</summary>
    public static string Default(string localAppData) => Resolve(Path.Combine(localAppData, Name), Path.Combine(localAppData, OldName));

    /// <summary>
    /// <paramref name="folder"/>, after moving <paramref name="oldFolder"/> there when it exists and the new one does not; the old
    /// folder when it cannot move yet. The database inside has its new name either way.
    /// </summary>
    public static string Resolve(string folder, string oldFolder)
    {
        var used = folder;
        if (!Directory.Exists(folder) && Directory.Exists(oldFolder))
        {
            try
            {
                Directory.Move(oldFolder, folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                used = oldFolder; // in use: moved at a later start
            }
        }
        RenameOldDatabase(used);
        return used;
    }

    /// <summary>The database of the old name in <paramref name="folder"/> becomes <see cref="DrumpilotDb.FileName"/>, with its journal
    /// files; copied when it cannot be moved. Nothing happens when the new one exists.</summary>
    public static void RenameOldDatabase(string folder)
    {
        var old = Path.Combine(folder, OldDatabaseName);
        var current = Path.Combine(folder, DrumpilotDb.FileName);
        if (!File.Exists(old) || File.Exists(current))
            return;
        foreach (var journal in Journals.Where(j => File.Exists(old + j)))
        {
            try
            {
                File.Move(old + journal, current + journal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                File.Copy(old + journal, current + journal, overwrite: true);
            }
        }
    }
}
