using Drumpilot.Core.Music;

namespace Drumpilot.Core.Editing;

/// <summary>A hit recorded from the kit (#72): when it was played, in the song's ticks (latency compensated), the note it makes
/// (instrument, zone, dynamic and articulation from the mapping; the offset is set by the quantizer) and its velocity.</summary>
public sealed record TakeHit(double Tick, Note Note, int Velocity);

/// <summary>A take applied to a song: the new song, the written bars it changed and the notes it wrote.</summary>
public sealed record TakeResult(Song Song, int FirstBar, int LastBar, int Notes);

/// <summary>
/// Recording from the kit into the editor (#72). A take is played over the song from a bar on; afterwards its hits are quantized to
/// the editor's grid and written into the bars they were played in (repeats resolved, as the song plays). Per beat, the hits snap to
/// the straight steps or, when they fit clearly better, to the triplet steps, so a shuffled beat becomes a triplet beat as in the
/// grid (#15). Replace clears the notes of the time the take passed, Add keeps them (overdub). Hits after the song's end go into new
/// bars at the end.
/// </summary>
public static class KitTake
{
    /// <summary>The other division of a beat is used when its timing error is below this share of the default division's.</summary>
    public const double SwitchRatio = 0.5;

    /// <summary>
    /// The song as it plays while recording: with Replace without its notes (the take replaces them), with Add as it is, and with
    /// <paramref name="extraBars"/> empty bars at the end so the take can go on past it.
    /// </summary>
    public static Song ForPlayback(Song song, bool replace, int extraBars)
    {
        var last = song.Measures[^1].TimeSignature;
        return song with
        {
            Measures = [.. song.Measures.Select(m => replace ? m with { Notes = [] } : m),
                .. Enumerable.Range(0, extraBars).Select(_ => new Measure { TimeSignature = last })],
        };
    }

    /// <summary>
    /// Applies a take that played from <paramref name="fromTick"/> (a bar start) to <paramref name="untilTick"/> (where it stopped).
    /// Hits more than half a step before the start (the count-in) are left out. With nothing to change the song is returned as is.
    /// </summary>
    public static TakeResult Apply(Song song, IReadOnlyList<TakeHit> hits, long fromTick, double untilTick, GridResolution resolution,
        bool triplets, bool replace)
    {
        var timeline = new Timeline(song);
        var bars = timeline.Measures.Select(m => new Bar(m.StartTick, m.WrittenIndex, song.Measures[m.WrittenIndex].TimeSignature)).ToList();

        // Bars past the end, appended to the written song: as far as the take went, and one more for a hit that snaps onto its start.
        var lastSignature = song.Measures[^1].TimeSignature;
        var reach = Math.Max(untilTick, hits.Count > 0 ? hits.Max(h => h.Tick) : 0);
        var end = timeline.TotalTicks;
        for (var written = song.Measures.Count; end <= reach + lastSignature.TicksPerMeasure; written++, end += lastSignature.TicksPerMeasure)
            bars.Add(new Bar(end, written, lastSignature));

        var first = BarAt(bars, fromTick);
        var (firstStraight, firstTriplet) = StepGrid.StepTicks(bars[first].Signature, resolution);
        var earliest = fromTick - Math.Min(firstStraight, firstTriplet) / 2.0;

        // Each hit in its bar and beat; a hit just before a beat belongs to that beat (it snaps onto it).
        var placed = new List<(int Bar, int Beat, double Rel, TakeHit Hit)>();
        foreach (var hit in hits.Where(h => h.Tick >= earliest))
        {
            var index = BarAt(bars, hit.Tick);
            var bar = bars[index];
            var offset = hit.Tick - bar.Start;
            var beatTicks = bar.Signature.TicksPerBeat;
            var (straight, triplet) = StepGrid.StepTicks(bar.Signature, resolution);
            var beat = Math.Max(0, (int)Math.Floor((offset + Math.Min(straight, triplet) / 2.0) / beatTicks));
            if (beat >= bar.Signature.Numerator)
            {
                offset -= bar.Signature.TicksPerMeasure;
                index++;
                beat = 0;
            }
            placed.Add((index, beat, offset - beat * beatTicks, hit));
        }

        // Per beat the division that fits the hits best, then each hit on its step; one note per instrument and step (the loudest).
        var notes = new Dictionary<(int Written, DrumInstrument Instrument, long Offset), (Note Note, int Velocity)>();
        foreach (var group in placed.GroupBy(p => (p.Bar, p.Beat)))
        {
            var bar = bars[group.Key.Bar];
            var (straight, triplet) = StepGrid.StepTicks(bar.Signature, resolution);
            var (usual, other) = triplets ? (triplet, straight) : (straight, triplet);
            var step = Error(group.Select(p => p.Rel), other) < SwitchRatio * Error(group.Select(p => p.Rel), usual) ? other : usual;
            foreach (var (_, beat, rel, hit) in group)
            {
                var index = group.Key.Bar;
                var position = beat * bar.Signature.TicksPerBeat + Math.Max(0, (long)Math.Round(rel / step, MidpointRounding.AwayFromZero) * step);
                if (position >= bar.Signature.TicksPerMeasure)
                {
                    position -= bar.Signature.TicksPerMeasure;
                    index++;
                }
                var key = (bars[index].Written, hit.Note.Instrument, position);
                if (!notes.TryGetValue(key, out var existing) || hit.Velocity > existing.Velocity)
                    notes[key] = (hit.Note with { Offset = position }, hit.Velocity);
            }
        }

        var measures = song.Measures.ToList();
        var changed = new SortedSet<int>();
        if (replace)
        {
            // The notes of the time the take passed, in every bar it passed (a repeated bar on each pass).
            foreach (var bar in bars.Where(b => b.Written < song.Measures.Count && b.Start < untilTick && b.Start + b.Signature.TicksPerMeasure > fromTick))
            {
                var measure = measures[bar.Written];
                var kept = measure.Notes.Where(n => bar.Start + n.Offset < fromTick || bar.Start + n.Offset >= untilTick).ToList();
                if (kept.Count == measure.Notes.Count)
                    continue;
                measures[bar.Written] = measure with { Notes = kept };
                changed.Add(bar.Written);
            }
        }
        foreach (var group in notes.GroupBy(n => n.Key.Written))
        {
            while (measures.Count <= group.Key)
                measures.Add(new Measure { TimeSignature = lastSignature });
            var measure = measures[group.Key];
            var written = group.Select(n => n.Value.Note).ToList();
            measures[group.Key] = measure with
            {
                Notes = [.. measure.Notes.Where(n => !written.Any(w => w.Instrument == n.Instrument && w.Offset == n.Offset)), .. written],
            };
            changed.Add(group.Key);
        }

        var firstBar = bars[first].Written;
        if (changed.Count == 0)
            return new TakeResult(song, firstBar, firstBar, 0);
        return new TakeResult(song with { Measures = measures }, changed.Min, changed.Max, notes.Count);
    }

    private readonly record struct Bar(long Start, int Written, TimeSignature Signature);

    // The last bar that starts at or before the tick (the first bar for a tick before the song).
    private static int BarAt(List<Bar> bars, double tick)
    {
        var index = bars.FindLastIndex(b => b.Start <= tick);
        return Math.Max(0, index);
    }

    // How far the hits are from the steps of this length, in ticks.
    private static double Error(IEnumerable<double> offsets, long step) => offsets.Sum(o => Math.Abs(o - Math.Round(o / step, MidpointRounding.AwayFromZero) * step));
}
