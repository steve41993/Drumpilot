using System.Runtime.CompilerServices;
using Drumpilot.Core.Music;

namespace Drumpilot.Notation;

/// <summary>Where the play cursor is drawn: the written measure, its x position and the staff it spans.</summary>
/// <param name="PlayedIndex">Index in the play order (repeats count again), for the "Bar n" display.</param>
public sealed record CursorPosition(int PlayedIndex, int MeasureIndex, double X, LayoutRect Staff, long Offset);

/// <summary>
/// Maps a song position (ticks on the played timeline) onto the rendered page (#22). The played measure (repeats and jumps
/// resolved by <see cref="Timeline"/>) gives the written measure; inside it the cursor moves linearly between the drawn beats,
/// from the measure's left edge to its right edge, so it glides through the bar at the music's pace. When the next bar follows to
/// the right in the same system, the last stretch leads to its first beat, so the cursor does not jump at the barline.
/// <see cref="LocateSmooth"/> evens out the speed (alphaTab does not space notes in proportion to time).
/// #206: it runs every frame (17 positions for the smoothing), so each layout gets an index of its measures and their beats once, and
/// a position is found in it without allocating.
/// </summary>
public static class NotationCursor
{
    public static CursorPosition? Locate(NotationLayout layout, Timeline timeline, Song song, double tick) =>
        Find(IndexOf(layout), timeline, song, tick) is { } spot ? spot.ToPosition() : null;

    /// <summary>
    /// <see cref="Locate"/> with the x position averaged over <paramref name="windowTicks"/> around the tick (one beat suits): the
    /// cursor (and the scrolling staff, #45) moves at an even pace instead of changing speed at every note, and still passes close to
    /// each note at its time. The average stays within the system and the bars in a row (a new system or a repeat still jumps), and
    /// within <paramref name="fromTick"/> (where the run started) and the song's end: at the start the cursor is exactly on its bar.
    /// </summary>
    public static CursorPosition? LocateSmooth(NotationLayout layout, Timeline timeline, Song song, double tick, double windowTicks, double fromTick = 0)
    {
        var index = IndexOf(layout);
        if (Find(index, timeline, song, tick) is not { } centre)
            return null;
        if (windowTicks <= 0)
            return centre.ToPosition();
        // Pairs on both sides, as far as both are in the same run of bars: towards a jump (new system, repeat) the window narrows
        // evenly, so the cursor still never goes back.
        const int Samples = 8; // each side
        var step = windowTicks / (2 * Samples);
        var sum = centre.X;
        var count = 1;
        for (var k = 1; k <= Samples; k++)
        {
            var (early, late) = (tick - k * step, tick + k * step);
            if (early < fromTick || late > timeline.TotalTicks
                || Continuous(Find(index, timeline, song, early)) is not { } before || Continuous(Find(index, timeline, song, late)) is not { } after)
                break;
            sum += before + after;
            count += 2;
        }
        return (centre with { X = sum / count }).ToPosition();

        double? Continuous(Spot? p) => p is { } s && Math.Abs(s.Staff.Y - centre.Staff.Y) <= 1
            && s.MeasureIndex - centre.MeasureIndex == s.PlayedIndex - centre.PlayedIndex ? s.X : null;
    }

    // A position as a value (no allocation); the public methods turn the one they return into a CursorPosition.
    private readonly record struct Spot(int PlayedIndex, int MeasureIndex, double X, LayoutRect Staff, long Offset)
    {
        public CursorPosition ToPosition() => new(PlayedIndex, MeasureIndex, X, Staff, Offset);
    }

    // A written measure on the page with its beats, sorted by offset.
    private sealed class MeasureEntry(MeasureLayout measure, long[] offsets, double[] xs, LayoutRect staff)
    {
        public MeasureLayout Measure { get; } = measure;
        public long[] Offsets { get; } = offsets;
        public double[] Xs { get; } = xs;

        /// <summary>The first beat's staff, else the measure's bounds.</summary>
        public LayoutRect Staff { get; } = staff;

        /// <summary>Where the cursor enters the measure: its first beat if it is on the downbeat, else a little right of the barline.</summary>
        public double FirstX => Offsets.Length > 0 && Offsets[0] == 0 ? Xs[0] : Measure.Bounds.X + Math.Min(12, Measure.Bounds.Width / 8);
    }

    private static readonly ConditionalWeakTable<NotationLayout, Dictionary<int, MeasureEntry>> Indexes = new();

    private static Dictionary<int, MeasureEntry> IndexOf(NotationLayout layout) => Indexes.GetValue(layout, l =>
    {
        var beats = l.Beats.GroupBy(b => b.MeasureIndex).ToDictionary(g => g.Key, g => g.OrderBy(b => b.Offset).ToArray());
        var index = new Dictionary<int, MeasureEntry>();
        foreach (var measure in l.Measures)
        {
            if (index.ContainsKey(measure.MeasureIndex))
                continue; // the first layout of a written measure, as before
            var sorted = beats.GetValueOrDefault(measure.MeasureIndex) ?? [];
            index[measure.MeasureIndex] = new MeasureEntry(measure, [.. sorted.Select(b => b.Offset)], [.. sorted.Select(b => b.X)],
                sorted.Length > 0 ? sorted[0].Staff : measure.Bounds);
        }
        return index;
    });

    private static Spot? Find(Dictionary<int, MeasureEntry> index, Timeline timeline, Song song, double tick)
    {
        if (timeline.Measures.Count == 0)
            return null;
        var played = PlayedAt(timeline, tick);
        var pm = timeline.Measures[played];
        if (!index.TryGetValue(pm.WrittenIndex, out var entry))
            return null;
        var length = song.Measures[pm.WrittenIndex].Length;
        var offset = Math.Clamp(tick - pm.StartTick, 0, length);
        var bounds = entry.Measure.Bounds;
        var end = bounds.X + bounds.Width - Math.Min(8, bounds.Width / 10);
        if (played + 1 < timeline.Measures.Count && timeline.Measures[played + 1].WrittenIndex == pm.WrittenIndex + 1
            && index.TryGetValue(pm.WrittenIndex + 1, out var next)
            && Math.Abs(next.Measure.Bounds.Y - bounds.Y) < 1 && Math.Abs(next.Measure.Bounds.X - bounds.Right) < 2)
            end = next.FirstX; // on into the next bar of the system

        // The anchors: the start (unless a beat is on it), the beats, the end at the measure's length.
        var leading = entry.Offsets.Length == 0 || entry.Offsets[0] > 0;
        var count = (leading ? 1 : 0) + entry.Offsets.Length + 1;
        var x = end;
        for (var i = 0; i + 1 < count; i++)
        {
            var (o1, x1) = Anchor(i);
            var (o2, x2) = Anchor(i + 1);
            if (offset > o2)
                continue;
            x = o2 > o1 ? x1 + (x2 - x1) * (offset - o1) / (o2 - o1) : x1;
            break;
        }
        return new Spot(played, pm.WrittenIndex, x, entry.Staff, (long)offset);

        (double Offset, double X) Anchor(int i)
        {
            if (leading && i == 0)
                return (0, bounds.X + Math.Min(12, bounds.Width / 8));
            var beat = i - (leading ? 1 : 0);
            return beat < entry.Offsets.Length ? (entry.Offsets[beat], entry.Xs[beat]) : (length, end);
        }
    }

    /// <summary>The played measure at a tick; before the song (count-in) the first one.</summary>
    public static int PlayedAt(Timeline timeline, double tick)
    {
        int low = 0, high = timeline.Measures.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (timeline.Measures[mid].StartTick <= tick)
                low = mid;
            else
                high = mid - 1;
        }
        return low;
    }
}
