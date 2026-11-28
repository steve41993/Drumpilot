using Drumpilot.Core.Music;

namespace Drumpilot.Core.Editing;

/// <summary>One cell of the step grid: the notes of one instrument row at one step.</summary>
/// <param name="Notes">Notes exactly on the step (usually one).</param>
/// <param name="HasOffGridNotes">The row has notes inside the step that are not on the grid (e.g. triplets in a 1/16 grid).</param>
public sealed record GridCell(DrumInstrument Instrument, long Offset, IReadOnlyList<Note> Notes, bool HasOffGridNotes)
{
    public bool IsSet => Notes.Count > 0;
}

/// <summary>The Grid selector of the editor (mockup 10): the straight division of every beat. Triplets are a separate switch (#97).</summary>
public enum GridResolution
{
    Eighth,
    Sixteenth,
    ThirtySecond,
}

/// <summary>One step (column) of the grid.</summary>
/// <param name="Ticks">Length of the step.</param>
/// <param name="Beat">Beat of the bar (0-based).</param>
/// <param name="IndexInBeat">Position inside the beat (0 = on the beat).</param>
/// <param name="StepsInBeat">Number of steps of this beat (beats may differ: straight or triplet).</param>
public sealed record GridStep(long Offset, long Ticks, int Beat, int IndexInBeat, int StepsInBeat, bool IsTriplet, string Label);

/// <summary>Rows, steps and labels of the step-grid editor (#13). Pure functions over the Core model.</summary>
public static class StepGrid
{
    /// <summary>Sixteenth notes; the grid selector (1/8, 1/32, triplets) follows in #15.</summary>
    public const long DefaultStepTicks = Ticks.PerQuarter / 4;

    /// <summary>Rows shown for every song, top to bottom as in the mockup (cymbals, hi-hat, snare, toms, kick).</summary>
    public static IReadOnlyList<DrumInstrument> DefaultRows { get; } =
    [
        DrumInstrument.Crash1, DrumInstrument.Ride, DrumInstrument.HiHat, DrumInstrument.HiHatPedal, DrumInstrument.Snare,
        DrumInstrument.Tom1, DrumInstrument.Tom2, DrumInstrument.FloorTom, DrumInstrument.Kick, DrumInstrument.Kick2,
    ];

    // Row order for all instruments: high to low on the kit, with the snare above the toms.
    private static readonly DrumInstrument[] RowOrder =
    [
        DrumInstrument.Crash1, DrumInstrument.Crash2, DrumInstrument.China, DrumInstrument.Splash, DrumInstrument.Ride,
        DrumInstrument.HiHat, DrumInstrument.HiHatPedal, DrumInstrument.Snare, DrumInstrument.Tom1, DrumInstrument.Tom2,
        DrumInstrument.Tom3, DrumInstrument.Tom4, DrumInstrument.FloorTom, DrumInstrument.Kick, DrumInstrument.Kick2, DrumInstrument.Cowbell,
        DrumInstrument.Tambourine, DrumInstrument.Clap, DrumInstrument.Other,
    ];

    /// <summary>Position of an instrument in the row order (top row = 0).</summary>
    public static int RowRank(DrumInstrument instrument) => Array.IndexOf(RowOrder, instrument);

    /// <summary>The default rows, the extra voices of the player's kit (#119), and a row for every other instrument the song uses
    /// (e.g. splash, china), in kit order.</summary>
    public static IReadOnlyList<DrumInstrument> RowsFor(Song song, IReadOnlyCollection<DrumInstrument>? kitVoices = null)
    {
        var used = song.Measures.SelectMany(m => m.Notes).Select(n => n.Instrument).ToHashSet();
        return RowOrder.Where(i => DefaultRows.Contains(i) || used.Contains(i) || kitVoices?.Contains(i) == true).ToList();
    }

    public static int StepCount(Measure measure, long stepTicks) => (int)(measure.Length / stepTicks);

    /// <summary>Counting syllables: the beat number on the beat, "e &amp; a" between sixteenths, "&amp;" between eighths,
    /// "trip let" in triplets.</summary>
    public static string StepLabel(long offset, TimeSignature signature, long stepTicks)
    {
        var beat = signature.TicksPerBeat;
        if (offset % beat == 0)
            return (offset / beat + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var position = (int)(offset % beat / stepTicks);
        return (beat / stepTicks) switch
        {
            4 => position switch { 1 => "e", 2 => "&", _ => "a" },
            8 => position switch { 2 => "e", 4 => "&", 6 => "a", _ => "" },
            2 => "&",
            3 => position == 1 ? "trip" : "let",
            6 => position switch { 2 => "trip", 4 => "let", _ => "" },
            12 => position switch { 4 => "trip", 8 => "let", _ => "" },
            _ => "",
        };
    }

    /// <summary>Straight step length of a grid resolution (a quarter note has <see cref="Ticks.PerQuarter"/> ticks).</summary>
    public static long StraightTicks(GridResolution resolution) => resolution switch
    {
        GridResolution.Eighth => Ticks.PerQuarter / 2,
        GridResolution.ThirtySecond => Ticks.PerQuarter / 8,
        _ => Ticks.PerQuarter / 4,
    };

    /// <summary>The step length of a straight and of a triplet beat in a bar of <paramref name="signature"/> at the resolution.</summary>
    public static (long Straight, long Triplet) StepTicks(TimeSignature signature, GridResolution resolution)
    {
        var beatTicks = signature.TicksPerBeat;
        var straight = Math.Min(StraightTicks(resolution), beatTicks);
        var straightPerBeat = beatTicks / straight;
        return (straight, beatTicks / (straightPerBeat % 2 == 0 ? straightPerBeat * 3 / 2 : 3 * straightPerBeat));
    }

    /// <summary>
    /// The steps of a bar, beat by beat (#15, #97). Every beat is straight or triplet: the resolution gives the straight division,
    /// <paramref name="triplets"/> makes triplets the default, and a beat whose notes only fit the other kind switches to it, so
    /// notes do not disappear from the grid. <paramref name="toggledBeats"/> flips single beats relative to that (an explicit
    /// switch wins; notes off the new grid show as dots). A triplet beat has 3/2 of the straight steps at the same resolution:
    /// 1/8 gives 3 per quarter, 1/16 gives 6, 1/32 gives 12.
    /// </summary>
    public static IReadOnlyList<GridStep> Steps(Measure measure, GridResolution resolution, bool triplets = false,
        IReadOnlySet<int>? toggledBeats = null)
    {
        var signature = measure.TimeSignature;
        var beatTicks = signature.TicksPerBeat;
        var (straight, triplet) = StepTicks(signature, resolution);
        var steps = new List<GridStep>();
        for (var beat = 0; beat < signature.Numerator; beat++)
        {
            var start = beat * beatTicks;
            var offsets = measure.Notes.Select(n => n.Offset - start).Where(o => o >= 0 && o < beatTicks).ToList();
            var isTriplet = triplets;
            bool Fits(long step) => offsets.All(o => o % step == 0);
            if (!Fits(isTriplet ? triplet : straight) && Fits(isTriplet ? straight : triplet))
                isTriplet = !isTriplet;
            if (toggledBeats?.Contains(beat) == true)
                isTriplet = !isTriplet;
            var stepTicks = isTriplet ? triplet : straight;
            var count = (int)(beatTicks / stepTicks);
            for (var i = 0; i < count; i++)
                steps.Add(new GridStep(start + i * stepTicks, stepTicks, beat, i, count, isTriplet,
                    StepLabel(start + i * stepTicks, signature, stepTicks)));
        }
        return steps;
    }

    public static GridCell Cell(Measure measure, DrumInstrument instrument, long offset, long stepTicks)
    {
        var row = measure.Notes.Where(n => n.Instrument == instrument).ToList();
        return new GridCell(instrument, offset, row.Where(n => n.Offset == offset).ToList(),
            row.Any(n => n.Offset > offset && n.Offset < offset + stepTicks));
    }

    /// <summary>Sticking letters of a step: "R", "L", "RL" (both hands) or "".</summary>
    public static string StickingAt(Measure measure, long offset)
    {
        var hands = measure.Notes.Where(n => n.Offset == offset && n.Sticking != Sticking.None).Select(n => n.Sticking).Distinct().Order();
        return string.Concat(hands.Select(s => s == Sticking.Right ? "R" : "L"));
    }
}
