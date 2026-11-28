using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;

namespace Drumpilot.App.ViewModels;

/// <summary>A third-party part Drumpilot ships or builds on, with its licence (ADR-0006, architecture.md#dependencies).</summary>
public sealed record Credit(string Name, string Licence, string Purpose, string Url);

/// <summary>
/// About Drumpilot (#172): version, commit and build date, the credits and licences of every part it ships, links, and the version
/// info copied for a bug report.
/// </summary>
public sealed partial class AboutPageViewModel(Func<string> audioOutput, Func<string> midiInput, Func<string, Task> copy)
    : PageViewModel(Strings.AboutTitle)
{
    /// <summary>#81: the public repository (a GitHub copy of each release; the work happens on a private Gitea).</summary>
    public const string RepositoryUrl = "https://github.com/steve41993/Drumpilot";

    /// <summary>#81: donations, as in the README and .github/FUNDING.yml.</summary>
    public const string PayPalUrl = "https://www.paypal.com/donate?hosted_button_id=BS7WDW28QRGTA";

    public const string SponsorsUrl = "https://github.com/sponsors/steve41993";

    /// <summary>#81: the licence files next to the exe.</summary>
    public static string LicenceFile => Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");

    public static string NoticesFile => Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.md");

    /// <summary>"0.1.14 · Build 19a02de" (#202).</summary>
    public string Version { get; } = AppInfo.VersionText;

    private static readonly System.Text.CompositeFormat BuiltFormat = System.Text.CompositeFormat.Parse(Strings.AboutBuilt);

    /// <summary>"built 2026-11-23".</summary>
    public string Build { get; } = AppInfo.BuildDate.Length > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, BuiltFormat, AppInfo.BuildDate) : "";

    public string IssuesUrl { get; } = RepositoryUrl + "/issues";

    /// <summary>What Drumpilot ships or runs on, as in architecture.md#dependencies (tools and test libraries left out).</summary>
    public IReadOnlyList<Credit> Credits { get; } =
    [
        new("Avalonia", "MIT", "User interface", "https://avaloniaui.net"),
        new("Inter (Avalonia.Fonts.Inter)", "SIL OFL 1.1", "Typeface", "https://rsms.me/inter"),
        new("CommunityToolkit.Mvvm", "MIT", "View models", "https://github.com/CommunityToolkit/dotnet"),
        new("alphaTab", "MPL-2.0", "Notation, import, SoundFont synthesizer", "https://www.alphatab.net"),
        new("AlphaSkia and Skia", "BSD-3-Clause", "Drawing the notation", "https://github.com/CoderLine/alphaSkia"),
        new("Bravura music font by Steinberg", "SIL OFL 1.1", "Music symbols of the notation", "https://github.com/steinbergmedia/bravura"),
        new("NAudio", "MIT", "ASIO and WASAPI output, MIDI input, decoding", "https://github.com/naudio/NAudio"),
        new("System.Speech", "MIT", "Spoken count-in", "https://github.com/dotnet/runtime"),
        new("Sonivox SoundFont", "Apache-2.0", "Default drum sounds of the synthesizer", "https://github.com/EmbeddedSynth/sonivox"),
        new("Naked Drums by Wilkinson Audio (SFZ by kinwie)", "CC BY 4.0", "The built-in sample kit (mixed and shortened)",
            "https://github.com/sfzinstruments/WilkinsonAudio.NakedDrums"),
        new("VST 3 SDK by Steinberg", "MIT", "Hosting VST3 instruments", "https://github.com/steinbergmedia/vst3sdk"),
        new("PDFium", "BSD-3-Clause / Apache-2.0", "PDF import", "https://pdfium.googlesource.com/pdfium"),
        new("SoundTouch (SoundTouch.Net)", "LGPL-2.1-or-later", "Time-stretch of backing tracks", "https://www.surina.net/soundtouch"),
        new("ONNX Runtime", "MIT", "Runs the drum-removal model", "https://onnxruntime.ai"),
        new("Spleeter 4stems model (Deezer)", "MIT (weights), Apache-2.0 (graph)", "Drum removal", "https://github.com/deezer/spleeter"),
        new("Entity Framework Core, SQLitePCLRaw and SQLite", "MIT, Apache-2.0, public domain", "The library database", "https://learn.microsoft.com/ef/core"),
        new("Model Context Protocol C# SDK", "Apache-2.0", "The AI assistant's MCP server", "https://github.com/modelcontextprotocol/csharp-sdk"),
        new(".NET", "MIT", "Runtime", "https://dotnet.microsoft.com"),
    ];

    [ObservableProperty]
    private string? _copied;

    /// <summary>Version, build, OS, runtime, audio output and MIDI input to the clipboard, for a bug report.</summary>
    [RelayCommand]
    private async Task CopyVersionInfoAsync()
    {
        await copy(AppInfo.Report(audioOutput(), midiInput()));
        Copied = Strings.AboutCopied;
    }
}
