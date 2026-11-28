using System.Security.Cryptography;
using AlphaTab;
using AlphaTab.Core.EcmaScript;
using AlphaTab.Importer;
using AtScore = AlphaTab.Model.Score;

namespace Drumpilot.Notation.Import;

/// <summary>A track of an imported file: what the review shows to pick the drum track (#32, #38).</summary>
/// <param name="Index">alphaTab's track index.</param>
/// <param name="Program">General MIDI program (melodic tracks), for the instrument name.</param>
/// <param name="Notes">Notes in the track, so empty tracks can be told apart.</param>
public sealed record ImportedTrack(int Index, string Name, bool IsPercussion, int Channel, int Program, int Notes);

/// <summary>A section marker of the file (e.g. "Chorus"), with its bars (1-based, inclusive, as written).</summary>
public sealed record ImportedSection(string Name, int FirstBar, int LastBar);

/// <summary>A file could not be imported; <see cref="Exception.Message"/> says why in words for the user.</summary>
public sealed class ImportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A parsed file before it is reviewed and stored (#32): metadata, tracks with a proposed drum track, sections, and the original
/// bytes and their hash (an already imported file is recognised by it). Converting the drum track to the Core model is #36.
/// </summary>
public sealed class ImportedFile
{
    private readonly Func<int, IReadOnlyDictionary<int, DrumSound?>?, QuantizeGrid, DrumConversion>? _convert;

    /// <param name="score">The alphaTab score (Guitar Pro, MusicXML); null for MIDI files, which bring their own conversion.</param>
    internal ImportedFile(string fileName, string format, byte[] data, AtScore? score,
        Func<int, IReadOnlyDictionary<int, DrumSound?>?, QuantizeGrid, DrumConversion>? convert = null)
    {
        FileName = fileName;
        Format = format;
        Data = data;
        Hash = FileImport.Hash(data);
        Score = score;
        _convert = convert;
    }

    public string FileName { get; }

    /// <summary>Human-readable format, e.g. "Guitar Pro 5", "MusicXML".</summary>
    public string Format { get; }

    /// <summary>Short format key for storage, e.g. "gp5", "gpx", "gp", "musicxml", "mxl" (the extension).</summary>
    public string FormatKey => Path.GetExtension(FileName).TrimStart('.').ToLowerInvariant();

    /// <summary>The file as it was, stored with the library item so it can be parsed again when the importers improve.</summary>
    public byte[] Data { get; }

    /// <summary>SHA-256 of <see cref="Data"/> (hex).</summary>
    public string Hash { get; }

    public required string Title { get; init; }
    public string? Artist { get; init; }
    public double TempoBpm { get; init; }
    public int Bars { get; init; }
    public TimeSpan Duration { get; init; }
    public required IReadOnlyList<ImportedTrack> Tracks { get; init; }

    /// <summary>The proposed drum track (a percussion track with the most notes), or null if the file has none.</summary>
    public int? DrumTrack { get; init; }

    public required IReadOnlyList<ImportedSection> Sections { get; init; }

    /// <summary>Bars of a sheet read from a PDF (#73) whose notes do not add up to their time signature: worth a look in the review.</summary>
    public int MisreadBars { get; init; }

    /// <summary>The drum track as a Core song (#36); <paramref name="choices"/> assigns or ignores sounds without a voice;
    /// <paramref name="grid"/> quantizes MIDI files (#35; notated formats are already on a grid).</summary>
    public DrumConversion ToSong(int trackIndex, IReadOnlyDictionary<int, DrumSound?>? choices = null, QuantizeGrid grid = QuantizeGrid.Auto) =>
        _convert?.Invoke(trackIndex, choices, grid) ?? DrumTrackConverter.Convert(this, trackIndex, choices);

    /// <summary>MIDI files are played timing, not notation: the review offers a quantization grid.</summary>
    public bool CanQuantize => _convert is not null && Format == "MIDI";

    /// <summary>The parsed alphaTab score, for the conversion (#36) and playback of the other tracks; null for MIDI files.</summary>
    internal AtScore? Score { get; }
}

/// <summary>
/// Reads music files into an <see cref="ImportedFile"/> (#32). Guitar Pro (GP3–GP7, GPX) and MusicXML are parsed by alphaTab, MIDI
/// and PDF (#73) by Drumpilot;
/// the importer is chosen by extension. Errors become an <see cref="ImportException"/> with a readable message.
/// </summary>
public static class FileImport
{
    private static readonly Dictionary<string, string> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        [".gp3"] = "Guitar Pro 3",
        [".gp4"] = "Guitar Pro 4",
        [".gp5"] = "Guitar Pro 5",
        [".gpx"] = "Guitar Pro 6",
        [".gp"] = "Guitar Pro 7",
        [".musicxml"] = "MusicXML",
        [".xml"] = "MusicXML",
        [".mxl"] = "MusicXML (compressed)",
        [".mid"] = "MIDI",
        [".midi"] = "MIDI",
        [".pdf"] = "PDF",
    };

    /// <summary>Extensions the file dialog offers, e.g. "*.gp5".</summary>
    public static IReadOnlyList<string> Patterns { get; } = Formats.Keys.Select(e => "*" + e).ToList();

    public static bool CanRead(string fileName) => Formats.ContainsKey(Path.GetExtension(fileName));

    /// <summary>Files a watched folder imports by itself: not PDFs, which are mostly not drum sheets (#73).</summary>
    public static bool CanWatch(string fileName) => CanRead(fileName) && !string.Equals(Path.GetExtension(fileName), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <exception cref="ImportException">Unsupported format, a damaged file, or a file without tracks.</exception>
    public static ImportedFile Read(byte[] data, string fileName)
    {
        if (!Formats.TryGetValue(Path.GetExtension(fileName), out var format))
            throw new ImportException($"{Path.GetFileName(fileName)}: this file type cannot be imported (Guitar Pro, MusicXML, MIDI or PDF).");
        if (format == "MIDI")
            return MidiImport.Read(data, fileName); // alphaTab does not import MIDI (#35)
        if (format == "PDF")
            return PdfImport.Read(data, fileName); // notation read from the page (#73)
        AtScore score;
        try
        {
            lock (NotationRenderer.AlphaTabSync)
                score = ScoreLoader.LoadScoreFromBytes(new Uint8Array(data), new Settings());
        }
        catch (Exception e)
        {
            throw new ImportException($"{Path.GetFileName(fileName)} could not be read; it may be damaged or a newer version ({e.Message}).", e);
        }
        if (score.Tracks.Count == 0 || score.MasterBars.Count == 0)
            throw new ImportException($"{Path.GetFileName(fileName)} contains no tracks.");
        if (format.StartsWith("MusicXML", StringComparison.Ordinal))
            MusicXmlInstruments.Name(score, data, compressed: format.Contains("compressed", StringComparison.Ordinal)); // #177

        var tracks = score.Tracks.Select(t => new ImportedTrack((int)t.Index, string.IsNullOrWhiteSpace(t.Name) ? $"Track {t.Index + 1}" : Clean(t.Name),
            t.Staves.Any(s => s.IsPercussion) || t.PlaybackInfo.PrimaryChannel == 9, (int)t.PlaybackInfo.PrimaryChannel, (int)t.PlaybackInfo.Program,
            t.Staves.SelectMany(s => s.Bars).SelectMany(b => b.Voices).SelectMany(v => v.Beats).Sum(b => b.Notes.Count))).ToList();
        return new ImportedFile(Path.GetFileName(fileName), format, data, score)
        {
            Title = string.IsNullOrWhiteSpace(score.Title) ? Path.GetFileNameWithoutExtension(fileName) : Clean(score.Title),
            Artist = string.IsNullOrWhiteSpace(score.Artist) ? null : Clean(score.Artist),
            TempoBpm = score.Tempo,
            Bars = score.MasterBars.Count,
            Duration = DurationOf(score),
            Tracks = tracks,
            DrumTrack = tracks.Where(t => t.IsPercussion && t.Notes > 0).OrderByDescending(t => t.Notes).FirstOrDefault()?.Index,
            Sections = SectionsOf(score),
        };
    }

    // alphaTab keeps MusicXML texts with non-breaking spaces; our UI and search want plain ones.
    internal static string Clean(string text) => text.Replace(' ', ' ').Trim();

    // Written bars × time signature at the tempo in force (repeats not unfolded: the review shows the written length).
    private static TimeSpan DurationOf(AtScore score)
    {
        double seconds = 0, bpm = score.Tempo > 0 ? score.Tempo : 120;
        foreach (var bar in score.MasterBars)
        {
            if (bar.TempoAutomations.Count > 0 && bar.TempoAutomations[0].Value > 0)
                bpm = bar.TempoAutomations[0].Value;
            var quarters = bar.TimeSignatureNumerator * 4.0 / bar.TimeSignatureDenominator;
            seconds += quarters * 60 / bpm;
        }
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>The section's text, else its marker letter, else "Section n" (1-based <paramref name="index"/> + 1): unnamed sections still need a chip.</summary>
    internal static string SectionName(AlphaTab.Model.Section section, int index) =>
        Clean(string.IsNullOrWhiteSpace(section.Text) ? section.Marker ?? "" : section.Text) is { Length: > 0 } name ? name : $"Section {index + 1}";

    private static List<ImportedSection> SectionsOf(AtScore score)
    {
        var starts = score.MasterBars.Where(b => b.Section is not null)
            .Select((b, i) => (Name: SectionName(b.Section!, i), Bar: (int)b.Index + 1)).ToList();
        return starts.Select((s, i) => new ImportedSection(s.Name, s.Bar, i + 1 < starts.Count ? starts[i + 1].Bar - 1 : score.MasterBars.Count)).ToList();
    }
}
