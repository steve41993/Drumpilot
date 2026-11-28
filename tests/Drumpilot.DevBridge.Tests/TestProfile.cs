using System.Runtime.CompilerServices;

namespace Drumpilot.DevBridge.Tests;

/// <summary>
/// #222: before any test runs, the data folder points to a temporary one, so no test can read, write or move the player's real
/// profile (%LOCALAPPDATA%\Drumpilot), whatever code it reaches.
/// </summary>
internal static class TestProfile
{
    public static string Folder { get; } = Path.Combine(Path.GetTempPath(), "DrumpilotTests", "profile-" + Environment.ProcessId);

#pragma warning disable CA2255 // a module initializer in a test assembly is what this is for
    [ModuleInitializer]
    internal static void Redirect() => Environment.SetEnvironmentVariable("DRUMPILOT_DATA_DIR", Folder);
#pragma warning restore CA2255
}
