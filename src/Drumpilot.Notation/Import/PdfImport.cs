using System.Globalization;
using System.Text.RegularExpressions;
using Drumpilot.Core.Music;
using Drumpilot.Notation.Import.Pdf;
using Drumpilot.Notation.Import.Sheet;

namespace Drumpilot.Notation.Import;

/// <summary>
/// PDF sheets (#73): clean, computer-drawn drum notation, whether the page draws it or holds it as a picture. Each page is rendered
/// with PDFium at resolutions that make a staff space <see cref="Spacings"/> pixels and read by <see cref="SheetReader"/>; the reading
/// whose bars add up best is kept.
/// The title is the largest text of the first page, labels above a staff (e.g. "Fill 1", "Chorus") become sections, and a written
/// tempo ("♩ = 96", "96 bpm") is kept. Scans and photos are #179.
/// </summary>
internal static partial class PdfImport
{
    /// <summary>The staff spaces in pixels a page is read at.</summary>
    public static readonly double[] Spacings = [14, 17, 20];

    private const double ProbeDpi = 150;

    public static ImportedFile Read(byte[] data, string fileName)
    {
        var name = Path.GetFileName(fileName);
        PdfPages pdf;
        try
        {
            pdf = new PdfPages(data);
        }
        catch (FormatException e)
        {
            throw new ImportException($"{name} could not be read: {e.Message}.", e);
        }
        catch (DllNotFoundException e)
        {
            throw new ImportException($"{name} could not be read: the PDF reader is missing ({e.Message}).", e);
        }

        using (pdf)
        {
            var systems = new List<SheetSystem>();
            var texts = new List<(int Page, PdfText Text)>();
            for (var page = 0; page < pdf.PageCount; page++)
            {
                // A quick look finds the staves; the page is then read at the resolution their size asks for.
                var probe = StaffFinder.Find(Sheet.InkMap.From(pdf.Render(page, ProbeDpi)));
                if (probe.Count == 0)
                {
                    texts.AddRange(pdf.Text(page, ProbeDpi).Select(t => (page, t)));
                    continue;
                }
                var spacing = probe.Select(s => s.Spacing).Order().ElementAt(probe.Count / 2);
                // Read at a few sizes and keep the reading whose bars add up best (then the one with the most notes: a symbol that is
                // too small or too blurred at one size is missed, not invented).
                var best = Spacings.Select(target =>
                {
                    var dpi = Math.Clamp(ProbeDpi * target / spacing, 100, 600);
                    var text = pdf.Text(page, dpi);
                    var read = SheetReader.Read(pdf.Render(page, dpi), page, text);
                    foreach (var system in read)
                        system.Sections.AddRange(LabelsAbove(system, read, text));
                    var (measures, mismatched) = SheetSong.Measures(read);
                    return (Read: read, Text: text, Mismatched: mismatched, Notes: measures.Sum(m => m.Notes.Count));
                }).OrderBy(r => r.Mismatched).ThenByDescending(r => r.Notes).First();
                texts.AddRange(best.Text.Select(t => (page, t)));
                systems.AddRange(best.Read);
            }
            if (systems.Count == 0 || systems.All(s => s.Bars.All(b => b.Events.Count == 0)))
                throw new ImportException($"{name} contains no drum notation that can be read. Clean, computer-drawn sheets can be imported; scans and photos cannot yet.");

            var title = Title(texts.Where(t => t.Page == 0).Select(t => t.Text).ToList()) ?? pdf.Title ?? Path.GetFileNameWithoutExtension(fileName);
            var tempo = Tempo(texts.Select(t => t.Text.Text)) ?? 120;
            var (measures, mismatched) = SheetSong.Measures(systems);
            var sections = Sections(systems);
            var song = new Song
            {
                Metadata = new SongMetadata(title),
                InitialTempoBpm = tempo,
                Measures = measures,
                Sections = sections,
            };
            var notes = measures.Sum(m => m.Notes.Count);
            var conversion = new DrumConversion(song, [], 0, []);
            return new ImportedFile(name, "PDF", data, null, (_, _, _) => conversion)
            {
                Title = title,
                TempoBpm = tempo,
                Bars = measures.Count,
                Duration = TimeSpan.FromSeconds(measures.Sum(m => m.TimeSignature.TicksPerMeasure) / (double)Ticks.PerQuarter * 60 / tempo),
                Tracks = [new ImportedTrack(0, "Drums", true, 9, 0, notes)],
                DrumTrack = 0,
                Sections = sections.Select(s => new ImportedSection(s.Name, s.FirstMeasure + 1, s.LastMeasure + 1)).ToList(),
                MisreadBars = mismatched,
            };
        }
    }

    // The largest text of the first page (a heading), if it is larger than the rest.
    private static string? Title(IReadOnlyList<PdfText> text)
    {
        var words = text.Where(t => t.Text.Count(char.IsLetterOrDigit) >= 2).ToList();
        if (words.Count == 0)
            return null;
        var largest = words.Max(t => t.Size);
        if (words.Count > 1 && largest < 1.15 * words.Where(t => t.Size < largest).Select(t => t.Size).DefaultIfEmpty(largest).Max())
            return null;
        return FileImport.Clean(string.Join(" ", words.Where(t => t.Size >= largest - 0.5).OrderBy(t => t.Top).ThenBy(t => t.Left).Select(t => t.Text)));
    }

    private static double? Tempo(IEnumerable<string> text)
    {
        foreach (var t in text)
            if (TempoPattern().Match(t) is { Success: true } m
                && double.TryParse(m.Groups["bpm"].Success ? m.Groups["bpm"].Value : m.Groups["bpm2"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bpm)
                && bpm is >= 30 and <= 300)
                return bpm;
        return null;
    }

    [GeneratedRegex(@"=\s*(?<bpm>\d{2,3})\b|\b(?<bpm2>\d{2,3})\s*bpm\b", RegexOptions.IgnoreCase)]
    private static partial Regex TempoPattern();

    // A label above a staff and left of its middle (e.g. "Fill 2", "Verse"): between the staff and the one before, near the staff.
    private static IEnumerable<string> LabelsAbove(SheetSystem system, List<SheetSystem> page, IReadOnlyList<PdfText> text)
    {
        var staff = system.Staff;
        var previous = page.Where(s => s.Staff.Bottom < staff.Top).Select(s => s.Staff.Bottom + 4 * s.Staff.Spacing).DefaultIfEmpty(0).Max();
        return text.Where(t => t.Text.Count(char.IsLetter) >= 2 && t.Bottom <= staff.Top && t.Top >= previous && t.Bottom >= staff.Top - 12 * staff.Spacing
                               && t.Left < (staff.Left + staff.Right) / 2.0)
            .OrderByDescending(t => t.Bottom).Take(1).Select(t => FileImport.Clean(t.Text));
    }

    private static List<Section> Sections(List<SheetSystem> systems)
    {
        var starts = new List<(string Name, int Bar)>();
        var bar = 0;
        foreach (var system in systems)
        {
            if (system.Bars.Count > 0)
                starts.AddRange(system.Sections.Select(name => (name, bar)));
            bar += system.Bars.Count;
        }
        return starts.Select((s, i) => new Section(s.Name, s.Bar, (i + 1 < starts.Count ? starts[i + 1].Bar : bar) - 1))
            .Where(s => s.LastMeasure >= s.FirstMeasure).ToList();
    }
}
