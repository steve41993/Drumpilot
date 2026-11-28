#if DEBUG
using System.Globalization;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Data;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.Dev;

/// <summary>
/// The import review for an assistant (dev bridge): open a file without the picker, read what the review shows, change it like
/// the player would (track, metadata, start bar, grid, sound assignment, previewed section), and add, practise or discard.
/// Everything goes through the review's view model, so the result is the same as in the UI.
/// </summary>
internal static class DevImport
{
    private static readonly string[] AudioFiles = [".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".wma"];

    public static async Task<object> OpenAsync(MainWindowViewModel main, string path)
    {
        // A recording becomes the backing track of the selected library item (#63), as with the Backing section's Attach.
        if (AudioFiles.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            if (main.Library.Selected is null)
                throw new InvalidOperationException("Select a library item to attach a backing track to.");
            await main.Library.AttachBackingAsync(path);
            return new { Backing = main.Library.BackingText, Error = main.Library.BackingStatus };
        }
        var result = await main.OpenImportAsync(path, askOnError: false);
        if (!result.IsOk)
            throw new ArgumentException(result.Error);
        return State(main.Import);
    }

    /// <param name="assign">"sound=voice" pairs separated by ';' — the sound by name or MIDI key, the voice by its label
    /// (as in <c>voices</c>) or "ignore", e.g. "Open Hi Conga=Tom 1; 58=ignore".</param>
    public static object Review(MainWindowViewModel main, string? track, string? title, string? artist, string? type, string? tags,
        int? startBar, string? grid, string? assign, string? section)
    {
        var page = Page(main);
        if (track is not null)
            page.SelectedTrack = page.Tracks.FirstOrDefault(t => t.Track.Index.ToString(CultureInfo.InvariantCulture) == track || t.Name.Equals(track, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new ArgumentException($"Unknown track '{track}'. Tracks: {string.Join(", ", page.Tracks.Select(t => $"{t.Track.Index} {t.Name}"))}.");
        if (title is not null)
            page.SongTitle = title;
        if (artist is not null)
            page.Artist = artist;
        if (type is not null)
            page.Type = Enum.Parse<LibraryItemType>(type, ignoreCase: true);
        if (tags is not null)
            page.Tags = tags;
        if (startBar is { } bar)
            page.StartBar = Math.Clamp(bar, 1, page.BarCount);
        if (grid is not null)
            page.SelectedGrid = page.Grids.FirstOrDefault(g => g.Grid.ToString().Equals(grid, StringComparison.OrdinalIgnoreCase) || g.Label == grid)
                                ?? throw new ArgumentException($"Unknown grid '{grid}'. Grids: {string.Join(", ", page.Grids.Select(g => g.Grid))}.");
        foreach (var pair in (assign ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
                throw new ArgumentException($"'{pair}' is not 'sound=voice'.");
            var row = page.Sounds.FirstOrDefault(r => r.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase) || r.Key.ToString(CultureInfo.InvariantCulture) == parts[0])
                      ?? throw new ArgumentException($"Unknown sound '{parts[0]}'. Sounds: {string.Join(", ", page.Sounds.Select(r => $"{r.Key} {r.Name}"))}.");
            row.Choice = parts[1].Equals("ignore", StringComparison.OrdinalIgnoreCase)
                ? page.VoiceChoices[^1]
                : page.VoiceChoices.FirstOrDefault(c => c.Label.Equals(parts[1], StringComparison.OrdinalIgnoreCase))
                  ?? throw new ArgumentException($"Unknown voice '{parts[1]}'. Voices: {string.Join(", ", page.VoiceChoices.Select(c => c.Label))}.");
        }
        if (section is not null)
        {
            var chip = page.Sections.FirstOrDefault(s => s.Name.Equals(section, StringComparison.OrdinalIgnoreCase));
            if (chip is null && page.Sections.FirstOrDefault(s => s.IsSelected) is { } selected)
                page.SelectSectionCommand.Execute(selected); // "" or an unknown name: back to the bars from the start
            else if (chip is { IsSelected: false })
                page.SelectSectionCommand.Execute(chip);
        }
        return State(page);
    }

    public static async Task<object> FinishAsync(MainWindowViewModel main, string action)
    {
        var page = Page(main);
        switch (action.ToLowerInvariant())
        {
            case "add":
                Ready(page);
                await page.AddCommand.ExecuteAsync(null);
                return new { Added = page.AddedItem, Page = main.CurrentPage.Title };
            case "practise":
            case "practice":
                Ready(page);
                await page.PractiseCommand.ExecuteAsync(null);
                return new { Practising = page.SongTitle, Page = main.CurrentPage.Title };
            case "update":
                if (!page.IsUpdate)
                    throw new InvalidOperationException("This file is not a changed file of a watch folder; use add.");
                Ready(page);
                await page.UpdateItemCommand.ExecuteAsync(null);
                return new { Updated = page.AddedItem, Page = main.CurrentPage.Title };
            case "discard":
                page.DiscardCommand.Execute(null);
                return new { Discarded = true, Page = main.CurrentPage.Title };
            default:
                throw new ArgumentException($"Unknown action '{action}'. Use add, update, practise or discard.");
        }
    }

    public static object State(ImportPageViewModel page)
    {
        var song = page.Result;
        return new
        {
            page.Heading,
            page.Summary,
            Existing = page.ExistingItem is null ? null : new { Item = page.ExistingItem, Text = page.ExistingText },
            Update = page.IsUpdate ? new { Text = page.UpdateText, BarsChanged = page.BarsChangedText } : null,
            Tracks = page.Tracks.Select(t => new { t.Track.Index, t.Name, t.Detail, t.Track.IsPercussion, t.Track.Notes, Selected = t == page.SelectedTrack }),
            page.HasNoDrumTrack,
            Title = page.SongTitle,
            page.Artist,
            Type = page.Type.ToString(),
            page.Tags,
            Tempo = page.TempoText,
            Bars = page.BarCount,
            StartBar = (int)page.StartBar,
            page.StartHint,
            Grid = page.CanQuantize ? page.SelectedGrid?.Grid.ToString() : null,
            Grids = page.CanQuantize ? page.Grids.Select(g => g.Grid.ToString()) : null,
            Sections = page.Sections.Select(s => new { s.Name, s.First, s.Last, Selected = s.IsSelected }),
            Sounds = page.Sounds.Select(r => new { r.Key, r.Name, r.Notes, Voice = r.Choice?.Label, r.Origin, r.IsOpen }),
            page.OpenSounds,
            CanAdd = page.AddCommand.CanExecute(null),
            Preview = page.PreviewTitle,
            // What the stored song will contain, per voice, so the result can be checked without a screenshot.
            Notes = song?.Measures.SelectMany(m => m.Notes)
                .GroupBy(n => $"{n.Instrument}{(n.Zone == default ? "" : " " + n.Zone)}{(n.Articulation == default ? "" : " " + n.Articulation)}")
                .OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count()),
            Voices = page.VoiceChoices.Select(c => c.Label),
        };
    }

    /// <param name="folders">New watch folders, separated by ';' (empty string = none); null keeps them.</param>
    /// <param name="action">"scan", "addAllReady", or null.</param>
    public static async Task<object> WatchAsync(MainWindowViewModel main, string? folders, string? action)
    {
        if (folders is not null)
            await main.Watch.SetFoldersAsync(folders.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        AddAllResult? added = null;
        switch (action?.ToLowerInvariant())
        {
            case null or "":
                break;
            case "scan":
                await main.Watch.ScanAsync();
                break;
            case "addallready":
                added = await main.Watch.AddAllReadyAsync();
                break;
            default:
                throw new ArgumentException($"Unknown action '{action}'. Use scan or addAllReady.");
        }
        return new
        {
            main.Watch.Folders,
            AddAllReady = added,
            Files = main.Watch.Entries.Select(e => new { e.Path, State = e.State.ToString(), e.IsChanged, e.LibraryItemId, e.Error, e.FirstSeen }),
            Pending = main.Watch.Pending.Count,
        };
    }

    private static ImportPageViewModel Page(MainWindowViewModel main) =>
        main.IsImportOpen && main.Import.File is not null ? main.Import : throw new InvalidOperationException("No import in review. Use import_open first.");

    private static void Ready(ImportPageViewModel page)
    {
        if (page.OpenSounds > 0)
            throw new InvalidOperationException($"Sounds without a voice: {string.Join(", ", page.Sounds.Where(r => r.IsOpen).Select(r => $"{r.Key} {r.Name}"))}. Assign or ignore them with import_review.");
    }
}
#endif
