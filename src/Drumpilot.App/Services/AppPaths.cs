namespace Drumpilot.App.Services;

/// <summary>Where Drumpilot keeps its data (<see cref="Data.DataFolder"/>, #218: data of the old name moves there once, #223: only
/// when nothing holds it open). <c>DRUMPILOT_DATA_DIR</c> overrides the folder (used for clean test profiles).</summary>
/// <remarks>#222: resolved on first use, never while a class merely loads: finding the folder may move the old one, which only the app
/// may do, never a test.</remarks>
public static class AppPaths
{
    public const string DataDirectoryVariable = "DRUMPILOT_DATA_DIR";

    private static readonly Lazy<Data.DataLocation> Location = new(() =>
        Environment.GetEnvironmentVariable(DataDirectoryVariable) is { Length: > 0 } custom
            ? new Data.DataLocation(custom, Data.DataFolder.RenameOldDatabase(custom))
            : Data.DataFolder.Default(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    public static string DataDirectory => Location.Value.Folder;

    /// <summary>The SQLite database (ADR-0003): <c>drumpilot.db</c>, or the old name for a run while that one is in use (#223).</summary>
    public static string DatabasePath => Location.Value.Database;
}
