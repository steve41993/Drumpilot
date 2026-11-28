using System.Security.Cryptography;
using System.Text;

namespace Drumpilot.DevBridge;

/// <summary>
/// The product bridge (#69): the app's named pipe for the MCP server's write tools (tags, new exercises, a book to import, a course).
/// Unlike the dev bridge it is part of Release builds. Its name holds a hash of the data folder, so the server reaches the app that
/// works on the same library (the installed app and a dev build with a test profile can run side by side). Same wire format as the
/// dev bridge; the pipe is restricted to the current Windows user.
/// </summary>
public static class ProductBridge
{
    public static string PipeName(string dataDirectory)
    {
        var normalized = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return $"Drumpilot.Product.v1.{hash}";
    }

    /// <summary>
    /// The player let an assistant use Drumpilot (#195): Settings → Library → AI assistant, saved as <c>assistantEnabled</c> in the data
    /// folder's <c>settings.json</c>. Off without the file or the setting; both the app's bridge and the server's tools check it.
    /// </summary>
    public static bool IsEnabled(string dataDirectory)
    {
        try
        {
            using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dataDirectory, SettingsFile))); // a BOM is fine
            return settings.RootElement.TryGetProperty("assistantEnabled", out var enabled) && enabled.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>The app's settings file in its data folder.</summary>
    public const string SettingsFile = "settings.json";

    /// <summary>What an assistant hears while the player has not switched it on (#195).</summary>
    public const string SwitchedOff =
        "The AI assistant is switched off in Drumpilot. The player can switch it on in Settings → Library → AI assistant.";

    /// <summary>The app's own data folder, as <c>AppPaths</c> has it: <c>DRUMPILOT_DATA_DIR</c> or %LOCALAPPDATA%\Drumpilot.</summary>
    public static string DefaultDataDirectory =>
        Environment.GetEnvironmentVariable("DRUMPILOT_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Drumpilot");
}

/// <summary>Methods of the product bridge (#69, #70).</summary>
public static class ProductMethods
{
    public const string Status = "status";
    public const string SetTags = "setTags";
    public const string CreateExercise = "createExercise";
    public const string ImportBook = "importBook";
    public const string CreateCourse = "createCourse";
    public const string ImportRead = "importRead";
    public const string ImportSuggest = "importSuggest";
}
