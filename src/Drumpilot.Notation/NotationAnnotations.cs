using Drumpilot.Core.Music;
using CoreNote = Drumpilot.Core.Music.Note;

namespace Drumpilot.Notation;

public enum AnnotationKind
{
    /// <summary>Accent (&gt;) right above the stem/beam end of its chord (#93).</summary>
    Accent,

    /// <summary>"o" above an open hi-hat.</summary>
    HiHatOpen,

    /// <summary>"+" where the hi-hat closes (after an open hi-hat, or set explicitly).</summary>
    HiHatClose,

    /// <summary>Sticking letters (R, L).</summary>
    Sticking,
}

public enum StickingPlacement
{
    /// <summary>One row below the staff (and below the feet stems), method-book style.</summary>
    Below,

    /// <summary>One row directly above the hands voice.</summary>
    Above,
}

/// <summary>Symbols drawn by Drumpilot on top of the alphaTab notation (alphaTab cannot draw or place them as drum notation needs).</summary>
/// <param name="X">Horizontal centre.</param>
/// <param name="Y">Vertical centre.</param>
/// <param name="Size">Font size for text (≈ 1.5 staff spaces); for <see cref="AnnotationKind.Accent"/> one staff space.</param>
public sealed record NotationAnnotation(AnnotationKind Kind, string Text, int MeasureIndex, long Offset, double X, double Y, double Size);

/// <summary>
/// Derives the annotations from the song and the rendered layout. Rows stack outwards from the stem ends that the drum renderer
/// reports (<see cref="NoteLayout.StemEnd"/>): accents first, then sticking (when above), then the hi-hat symbols. The staff
/// geometry (top line, space height) is fitted per system from the noteheads and their known staff lines.
/// </summary>
internal static class AnnotationBuilder
{
    // Half heights of the rows and the gap between rows, in staff spaces.
    private const double Gap = 0.45;
    private const double AccentHalf = 0.4;
    private const double SymbolHalf = 0.55;
    private const double StickingHalf = 0.8;

    private sealed record Mark(int Measure, CoreNote Note, AnnotationKind Kind, string Text);

    public static List<NotationAnnotation> Build(Song song, IReadOnlyList<NoteLayout> notes, IReadOnlyList<MeasureLayout> measures,
        DrumKitLayout kit, StickingPlacement placement)
    {
        var byNote = new Dictionary<(int, CoreNote), NoteLayout>();
        foreach (var n in notes)
            byNote.TryAdd((n.Note.MeasureIndex, n.Note.Note), n);

        var marks = Marks(song).Where(m => byNote.ContainsKey((m.Measure, m.Note))).ToList();
        if (marks.Count == 0)
            return [];

        var rows = Rows(notes, measures, kit, marks, placement);
        var result = new List<NotationAnnotation>();
        foreach (var mark in marks)
        {
            if (!rows.TryGetValue(mark.Measure, out var r))
                continue;
            var layout = byNote[(mark.Measure, mark.Note)];
            var y = mark.Kind switch
            {
                AnnotationKind.Accent => AccentY(layout, r),
                AnnotationKind.Sticking => placement == StickingPlacement.Below ? r.StickingBelow : r.StickingAbove,
                _ => r.HiHat,
            };
            var size = mark.Kind == AnnotationKind.Accent ? r.Space : r.Space * 1.5;
            result.Add(new NotationAnnotation(mark.Kind, mark.Text, mark.Measure, mark.Note.Offset, layout.Head.CenterX, y, size));
        }
        return result;
    }

    /// <summary>
    /// Text rows each measure needs above the staff: accents, hi-hat symbols, and sticking when it is placed above. The score
    /// converter reserves them, so alphaTab's section and tempo texts move up instead of overlapping the annotations.
    /// </summary>
    public static int[] RowsAbove(Song song, StickingPlacement placement)
    {
        var rows = new int[song.Measures.Count];
        foreach (var group in Marks(song).GroupBy(m => m.Measure))
            rows[group.Key] = (group.Any(m => m.Kind == AnnotationKind.Accent) ? 1 : 0)
                              + (group.Any(m => m.Kind is AnnotationKind.HiHatOpen or AnnotationKind.HiHatClose) ? 1 : 0)
                              + (placement == StickingPlacement.Above && group.Any(m => m.Kind == AnnotationKind.Sticking) ? 2 : 0); // capital letters plus gap need more than one line of alphaTab text (#96)
        // Our rows are a little taller than alphaTab's text lines: where a section name sits above them, one more line keeps it clear.
        foreach (var section in song.Sections)
            if (section.FirstMeasure < rows.Length && rows[section.FirstMeasure] > 0)
                rows[section.FirstMeasure]++;
        return rows;
    }

    /// <summary>Whether the sticking row is drawn below the staff.</summary>
    public static bool HasRowBelow(Song song, StickingPlacement placement) =>
        placement == StickingPlacement.Below && Marks(song).Any(m => m.Kind == AnnotationKind.Sticking);

    private static List<Mark> Marks(Song song)
    {
        var marks = new List<Mark>();
        CollectAccents(song, marks);
        CollectHiHatMarks(song, marks);
        CollectSticking(song, marks);
        return marks;
    }

    /// <summary>One accent per chord (a chord is struck together, the accent applies to the stroke).</summary>
    private static void CollectAccents(Song song, List<Mark> marks)
    {
        for (var m = 0; m < song.Measures.Count; m++)
            foreach (var chord in song.Measures[m].Notes.Where(n => n.Dynamic == Dynamic.Accent).GroupBy(n => n.Offset))
                marks.Add(new Mark(m, chord.First(), AnnotationKind.Accent, ">"));
    }

    /// <summary>
    /// "o" on open hi-hats; "+" on the first closing event (closed hi-hat or hi-hat foot) after an open/half-open hi-hat, and wherever
    /// <see cref="Articulation.Closed"/> is set. Follows the written order of the score.
    /// </summary>
    private static void CollectHiHatMarks(Song song, List<Mark> marks)
    {
        var open = false;
        for (var m = 0; m < song.Measures.Count; m++)
            foreach (var chord in song.Measures[m].Notes.GroupBy(n => n.Offset).OrderBy(g => g.Key))
            {
                var hiHat = chord.Where(n => n.Instrument is DrumInstrument.HiHat or DrumInstrument.HiHatPedal).ToList();
                if (hiHat.Count == 0)
                    continue;
                // The "+" goes on the hit that closes, preferring the hand note so it sits above that column.
                var opener = hiHat.FirstOrDefault(n => n.Instrument == DrumInstrument.HiHat && (n.Articulation & (Articulation.Open | Articulation.HalfOpen)) != 0);
                if (opener is not null)
                {
                    if (opener.Articulation.HasFlag(Articulation.Open))
                        marks.Add(new Mark(m, opener, AnnotationKind.HiHatOpen, "o"));
                    open = true;
                    continue;
                }
                var closer = hiHat.FirstOrDefault(n => n.Articulation.HasFlag(Articulation.Closed))
                             ?? (open ? hiHat.OrderBy(n => n.Instrument == DrumInstrument.HiHat ? 0 : 1).First() : null);
                if (closer is not null)
                {
                    marks.Add(new Mark(m, closer, AnnotationKind.HiHatClose, "+"));
                    open = false;
                }
            }
    }

    private static void CollectSticking(Song song, List<Mark> marks)
    {
        for (var m = 0; m < song.Measures.Count; m++)
            foreach (var chord in song.Measures[m].Notes.Where(n => n.Sticking != Sticking.None).GroupBy(n => n.Offset))
            {
                var text = ScoreConverter.StickingText(chord);
                marks.Add(new Mark(m, chord.First(), AnnotationKind.Sticking, text));
            }
    }

    private sealed record MeasureRows(double Space, double Top, double Bottom, double HiHat, double StickingAbove, double StickingBelow);

    /// <summary>Accents sit right above their own stem end (beams are horizontal, so a beam group gets one line of accents).</summary>
    private static double AccentY(NoteLayout note, MeasureRows r) =>
        Math.Min(r.Top - 0.5 * r.Space, note.StemEnd ?? note.Head.Y) - (Gap + AccentHalf) * r.Space;

    /// <summary>Row positions per measure. Sticking rows are aligned across the measures of a system that have sticking.</summary>
    private static Dictionary<int, MeasureRows> Rows(IReadOnlyList<NoteLayout> notes, IReadOnlyList<MeasureLayout> measures, DrumKitLayout kit,
        List<Mark> marks, StickingPlacement placement)
    {
        var result = new Dictionary<int, MeasureRows>();
        foreach (var system in measures.GroupBy(m => Math.Round(m.Bounds.Y)))
        {
            var indices = system.Select(m => m.MeasureIndex).ToHashSet();
            var inSystem = notes.Where(n => indices.Contains(n.Note.MeasureIndex)).ToList();
            if (inSystem.Count == 0)
                continue;
            var (top, space) = FitStaff(inSystem, kit);
            var bottom = top + 4 * space;

            var probe = new MeasureRows(space, top, bottom, 0, 0, 0);
            var perMeasure = new Dictionary<int, (double Above, double Below, bool Sticking)>();
            foreach (var i in indices)
            {
                var inMeasure = marks.Where(m => m.Measure == i).ToList();
                var heads = inSystem.Where(n => n.Note.MeasureIndex == i).ToList();
                var accents = inMeasure.Where(m => m.Kind == AnnotationKind.Accent)
                    .Select(m => AccentY(heads.First(n => n.Note.Note == m.Note), probe)).ToList();

                // Above: beyond the stem/beam ends (or noteheads) and the accents, never inside the staff.
                var above = heads.Select(n => n.StemEnd ?? n.Head.Y)
                    .Concat(accents.Select(y => y - AccentHalf * space))
                    .Append(top - 0.5 * space).Min();
                // Below: all stems point up, so the lowest notehead (e.g. the hi-hat foot) is the limit; never inside the staff.
                var below = heads.Select(n => n.Head.Bottom).Append(bottom + 0.5 * space).Max();
                perMeasure[i] = (above, below, inMeasure.Any(m => m.Kind == AnnotationKind.Sticking));
            }

            var withSticking = perMeasure.Where(p => p.Value.Sticking).Select(p => p.Value).ToList();
            var stickingAbove = withSticking.Select(p => p.Above).DefaultIfEmpty(perMeasure.Values.Min(p => p.Above)).Min()
                                - (Gap + StickingHalf) * space;
            var stickingBelow = perMeasure.Values.Max(p => p.Below) + (Gap + StickingHalf) * space;
            foreach (var (i, p) in perMeasure)
            {
                // With sticking above, the hi-hat symbols go beyond the sticking row in the measures that have one.
                var hiHatBase = placement == StickingPlacement.Above && p.Sticking ? stickingAbove - StickingHalf * space : p.Above;
                var hiHat = hiHatBase - (Gap + SymbolHalf) * space;
                result[i] = new MeasureRows(space, top, bottom, hiHat, stickingAbove, stickingBelow);
            }
        }
        return result;
    }

    /// <summary>centreY = top + line · half → least squares over the noteheads; a single line falls back to the notehead height.</summary>
    private static (double Top, double Space) FitStaff(List<NoteLayout> notes, DrumKitLayout kit)
    {
        var lines = notes.Select(n => (double)kit.Glyphs[kit.ArticulationIndex(n.Note.Note)].StaffLine).ToList();
        var ys = notes.Select(n => n.Head.CenterY).ToList();
        double half;
        if (lines.Distinct().Count() > 1)
        {
            var ml = lines.Average();
            var my = ys.Average();
            half = lines.Zip(ys, (l, y) => (l - ml) * (y - my)).Sum() / lines.Sum(l => (l - ml) * (l - ml));
        }
        else
        {
            half = notes.Average(n => n.Head.Height) / 2;
        }
        return (lines.Zip(ys, (l, y) => y - l * half).Average(), 2 * half);
    }
}
