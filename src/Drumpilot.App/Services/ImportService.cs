using Drumpilot.Core.Music;
using Drumpilot.Data;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.Services;

/// <summary>The outcome of opening a file: the parsed file, or the reason it could not be read.</summary>
/// <param name="ExistingItem">The library item already imported from the same file (same hash), or null.</param>
/// <param name="Remembered">Voices the player chose for sounds without one in earlier reviews (#122), by sound key; null = ignore.</param>
public sealed record ImportResult(ImportedFile? File, string? Error, int? ExistingItem = null, IReadOnlyDictionary<int, DrumSound?>? Remembered = null)
{
    public bool IsOk => File is not null;
}

/// <summary>
/// The import pipeline (#32): open a file → parse it in the background → review (#38) → add it to the library with its original
/// file, or discard it. Nothing is stored before the review. A file that was imported before is recognised by its hash.
/// </summary>
public sealed class ImportService(LibraryService library)
{
    /// <summary>For the open-file dialog.</summary>
    public static IReadOnlyList<string> Patterns => FileImport.Patterns;

    public static bool CanRead(string path) => FileImport.CanRead(path);

    /// <summary>Reads and parses a file off the UI thread; errors come back as text, not exceptions.</summary>
    public async Task<ImportResult> OpenAsync(string path)
    {
        try
        {
            var file = await Task.Run(() => FileImport.Read(File.ReadAllBytes(path), path));
            return new ImportResult(file, null, await library.FindImportAsync(file.Hash), await RememberedAsync());
        }
        catch (ImportException e)
        {
            return new ImportResult(null, e.Message);
        }
        catch (IOException e)
        {
            return new ImportResult(null, $"{Path.GetFileName(path)} could not be opened: {e.Message}");
        }
        catch (UnauthorizedAccessException e)
        {
            return new ImportResult(null, $"{Path.GetFileName(path)} could not be opened: {e.Message}");
        }
    }

    /// <summary>The remembered sound choices (#122).</summary>
    public async Task<IReadOnlyDictionary<int, DrumSound?>> RememberedAsync() =>
        (await library.ImportChoicesAsync()).ToDictionary(c => c.Key, c => c.Instrument is { } i ? new DrumSound(i, c.Zone, c.Articulation) : (DrumSound?)null);

    /// <summary>Remembers the player's choices for the next imports; "no sound" (key -1) is not a sound to remember.</summary>
    public Task RememberAsync(IReadOnlyDictionary<int, DrumSound?> choices) =>
        library.RememberImportChoicesAsync(choices.Where(c => c.Key >= 0)
            .Select(c => new RememberedSound(c.Key, c.Value?.Instrument, c.Value?.Zone ?? Zone.Default, c.Value?.Articulation ?? Articulation.None)).ToList());

    public Task<int> ForgetAsync() => library.ForgetImportChoicesAsync();

    /// <summary>Stores the reviewed song with the original file; returns the new library item.</summary>
    public Task<int> AddAsync(ImportedFile file, Song song, LibraryItemType type) =>
        library.AddImportedAsync(song, type, Source(file));

    /// <summary>Update item (#121): a changed file replaces the item it was imported as, which keeps its id and progress.</summary>
    public Task<bool> ReplaceAsync(int id, ImportedFile file, Song song, LibraryItemType type) =>
        library.ReplaceImportAsync(id, song, type, Source(file));

    private static ImportSource Source(ImportedFile file) => new(file.FileName, file.FormatKey, file.Data, file.Hash);

    /// <summary>
    /// "Add all ready" (#121): adds the file as the review would propose it, if nothing is left to decide: a drum track was detected and
    /// every sound has a voice by default or by a remembered choice (#122). Otherwise the file needs its review.
    /// </summary>
    public async Task<ReadyImport> AddIfReadyAsync(string path)
    {
        var opened = await OpenAsync(path);
        if (opened.File is not { } file)
            return new ReadyImport(null, opened.Error);
        if (opened.ExistingItem is { } existing)
            return new ReadyImport(existing, null);
        if (file.DrumTrack is not { } track)
            return new ReadyImport(null, null);
        var conversion = await Task.Run(() => file.ToSong(track, opened.Remembered));
        if (conversion.Unmapped.Count > 0)
            return new ReadyImport(null, null);
        var song = Trim(conversion.Song, FirstBarWithNotes(conversion.Song));
        song = song with { Metadata = new SongMetadata(file.Title, file.Artist) };
        return new ReadyImport(await AddAsync(file, song, LibraryItemType.Song), null);
    }

    /// <summary>The first bar (0-based) with notes: long empty intros are left out (#38).</summary>
    public static int FirstBarWithNotes(Song song) => Math.Max(0, song.Measures.ToList().FindIndex(m => m.Notes.Count > 0));

    /// <summary>The song from <paramref name="first"/> (0-based), at most <paramref name="count"/> bars; sections and jumps that
    /// fall outside are dropped, so the part stands on its own.</summary>
    public static Song Trim(Song song, int first, int? count = null)
    {
        first = Math.Clamp(first, 0, Math.Max(0, song.Measures.Count - 1));
        var last = count is { } c ? Math.Min(song.Measures.Count, first + c) - 1 : song.Measures.Count - 1;
        if (first == 0 && last == song.Measures.Count - 1)
            return song;
        var measures = song.Measures.Skip(first).Take(last - first + 1).Select(m => m with { Jump = Jump.None, Marker = Marker.None }).ToList();
        var bpm = song.Measures.Take(first + 1).SelectMany(m => m.TempoMarks).LastOrDefault()?.Bpm ?? song.InitialTempoBpm;
        return song with
        {
            InitialTempoBpm = bpm,
            Measures = measures,
            Sections = song.Sections.Where(s => s.LastMeasure >= first && s.FirstMeasure <= last)
                .Select(s => s with { FirstMeasure = Math.Max(0, s.FirstMeasure - first), LastMeasure = Math.Min(last, s.LastMeasure) - first }).ToList(),
        };
    }
}

/// <summary>The outcome of <see cref="ImportService.AddIfReadyAsync"/>: the library item (added, or the file was already in it), the
/// reason the file could not be read, or neither: it needs its review.</summary>
public sealed record ReadyImport(int? Item, string? Error)
{
    public bool NeedsReview => Item is null && Error is null;
}
