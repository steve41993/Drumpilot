using System.Text.RegularExpressions;
using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Tests;

/// <summary>
/// The help is kept up to date (workflow.md): every keyboard shortcut the app registers is in the player help (docs/help), on the
/// page of its view or among the keyboard shortcuts, so a new or changed command fails here until the help says so.
/// </summary>
public sealed partial class HelpCoverageTests
{
    private static string HelpFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Drumpilot.slnx")))
            dir = dir.Parent;
        return Path.Combine(dir.FullName, "docs", "help");
    }

    // The help page of each view; the keyboard shortcuts page counts for every view, and a global key may be on any page.
    private static string[] PagesOf(CommandScope scope) => scope switch
    {
        CommandScope.Global => ["*"],
        CommandScope.Library or CommandScope.Import => ["library"],
        CommandScope.Editor => ["editor"],
        CommandScope.Play or CommandScope.Metronome => ["play"],
        CommandScope.Courses => ["courses"],
        CommandScope.Settings => ["setup", "sounds"],
        CommandScope.Align or CommandScope.DrumlessAlign => ["backing"],
        _ => [],
    };

    // The keys the help pages name: <kbd>Ctrl+N</kbd>, and each key of a range like <kbd>Ctrl+1</kbd> … <kbd>Ctrl+6</kbd>.
    private static HashSet<string> DocumentedKeys(string pattern)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in Directory.GetFiles(HelpFolder(), pattern + ".md"))
        {
            var text = File.ReadAllText(page);
            foreach (Match m in Kbd().Matches(text))
                keys.Add(Normalize(m.Groups[1].Value));
            foreach (Match m in KbdRange().Matches(text))
                for (var i = m.Groups[2].Value[0] - '0'; i <= m.Groups[3].Value[0] - '0'; i++)
                    keys.Add(Normalize(m.Groups[1].Value + (char)('0' + i)));
        }
        return keys;
    }

    private static string Normalize(string key) => key.Replace(" ", "").Replace("−", "Minus").Replace("Plus", "+").Replace("Minus", "-")
        .Replace("Left", "←").Replace("Right", "→").Replace("Up", "↑").Replace("Down", "↓");

    [GeneratedRegex(@"<kbd>([^<]+)</kbd>")]
    private static partial Regex Kbd();

    [GeneratedRegex(@"<kbd>([^<]*?)(\d)</kbd>\s*…\s*<kbd>[^<]*?(\d)</kbd>")]
    private static partial Regex KbdRange();

    [Fact]
    public void Every_shortcut_of_the_app_is_in_the_help()
    {
        var registry = new CommandRegistry();
        var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"), "settings.json"));
        _ = new MainWindowViewModel(new SettingsPageViewModel(store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()), registry,
            TestLibrary.Create());
        var shortcuts = DocumentedKeys("shortcuts");
        bool Documented(AppCommand command, string key) =>
            shortcuts.Contains(key) || PagesOf(command.Scope).Any(page => DocumentedKeys(page).Contains(key));
        var missing = registry.Commands
            .Where(c => !c.Gestures.Any(g => Documented(c, Normalize(CommandRegistry.Format(g)))))
            .Select(c => $"{c.Scope}: {c.Id} {c.GestureText} ({c.Title})")
            .ToList();
        missing.ShouldBeEmpty(string.Join(Environment.NewLine, missing));
    }
}
