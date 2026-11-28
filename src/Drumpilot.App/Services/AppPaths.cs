namespace Drumpilot.App.Services;

/// <summary>Where Drumpilot keeps its data (<see cref="Data.DataFolder"/>, #218: data of the old name moves there once).
/// <c>DRUMPILOT_DATA_DIR</c> overrides it (used for clean test profiles).</summary>
public static class AppPaths
{
    public const string DataDirectoryVariable = "DRUMPILOT_DATA_DIR";

    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable(DataDirectoryVariable) is { Length: > 0 } custom
            ? Custom(custom)
            : Data.DataFolder.Default(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private static string Custom(string folder)
    {
        Data.DataFolder.RenameOldDatabase(folder);
        return folder;
    }

    /// <summary>The SQLite database (ADR-0003).</summary>
    public static string DatabasePath { get; } = Path.Combine(DataDirectory, Data.DrumpilotDb.FileName);
}
