using System.Diagnostics;

namespace Drumpilot.App.Services;

/// <summary>A help topic (#171): its page id, title, one-line summary, and its plain text for the search.</summary>
public sealed record HelpTopic(string Id, string Title, string Summary, string Text = "");

/// <summary>
/// The help (#171): docs/help/*.md built into HTML pages under <c>Help\</c> next to the app (tools/HelpBuilder, at build time), opened
/// in the default browser, so it works offline. <c>topics.tsv</c> lists them for the Help page.
/// </summary>
public static class HelpTopics
{
    public static string Folder { get; } = Path.Combine(AppContext.BaseDirectory, "Help");

    public const string Index = "index";

    /// <summary>The topics in their order (the overview first); none when the help is missing.</summary>
    public static IReadOnlyList<HelpTopic> All { get; } = Read();

    private static List<HelpTopic> Read()
    {
        try
        {
            return [.. File.ReadAllLines(Path.Combine(Folder, "topics.tsv"))
                .Select(line => line.Split('\t'))
                .Where(parts => parts.Length >= 2)
                .Select(parts => new HelpTopic(parts[0], parts[1], parts.Length > 2 ? parts[2] : "", parts.Length > 3 ? parts[3] : ""))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Opens a topic's page in the default browser (the overview if the topic is unknown).</summary>
    public static void Open(string id)
    {
        var path = Path.Combine(Folder, id + ".html");
        if (!File.Exists(path))
            path = Path.Combine(Folder, Index + ".html");
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }
}
