using System.Reflection;
using System.Runtime.InteropServices;

namespace Drumpilot.App.Services;

/// <summary>
/// The app's version (#172): <c>0.1.x</c> during this cycle, x = the milestone (Directory.Build.props), with the build id (#202: the
/// short hash of the commit it was built from, which the SDK appends to the informational version) and the build date
/// (AssemblyMetadata "BuildDate").
/// </summary>
public static class AppInfo
{
    private static readonly Assembly App = typeof(AppInfo).Assembly;

    private static readonly string Informational =
        App.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? App.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>E.g. <c>0.1.12</c>.</summary>
    public static string Version { get; } = Informational.Split('+')[0];

    /// <summary>The build id (#202): the commit the build is based on, shortened to 7 characters; empty if the build had none.</summary>
    public static string BuildId { get; } = BuildIdOf(Informational);

    /// <summary>E.g. <c>0.1.12+71fa8ae</c>.</summary>
    public static string FullVersion { get; } = BuildId.Length > 0 ? $"{Version}+{BuildId}" : Version;

    /// <summary>E.g. <c>0.1.12 · Build 71fa8ae</c> (#202), as the About page, the splash and the copied version info show it.</summary>
    public static string VersionText { get; } = VersionTextOf(Version, BuildId);

    /// <summary>The build's UTC date (yyyy-MM-dd); empty if unknown.</summary>
    public static string BuildDate { get; } =
        App.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildDate")?.Value ?? "";

    /// <summary>The short commit of an informational version (<c>0.1.12+71fa8ae…</c>); empty without one.</summary>
    internal static string BuildIdOf(string informational) =>
        informational.Split('+') is [_, var commit, ..] && commit.Length > 0 ? commit[..Math.Min(7, commit.Length)] : "";

    internal static string VersionTextOf(string version, string buildId) =>
        buildId.Length > 0 ? $"{version} · {Resources.Strings.AboutBuild} {buildId}" : version;

    /// <summary>For bug reports: version and build id, build date, OS, runtime, and the audio output and MIDI input in use.</summary>
    public static string Report(string audioOutput, string midiInput) => string.Join(Environment.NewLine,
        $"Drumpilot {VersionText}" + (BuildDate.Length > 0 ? $" (built {BuildDate})" : ""),
        $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}",
        $"{RuntimeInformation.FrameworkDescription}",
        $"Audio: {audioOutput}",
        $"MIDI: {midiInput}");
}
