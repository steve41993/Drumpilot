using System.Text.Json.Serialization;

namespace Drumpilot.Core.Music;

/// <summary>Navigation markers that jumps refer to.</summary>
public enum Marker
{
    None,
    Segno,
    Coda,
    Fine,
}

/// <summary>Instruction executed at the end of a measure.</summary>
public enum Jump
{
    None,
    DaCapo,
    DaCapoAlFine,
    DaCapoAlCoda,
    DalSegno,
    DalSegnoAlFine,
    DalSegnoAlCoda,

    /// <summary>"To Coda": jump to the coda, but only after a D.C./D.S. al Coda jump has been taken.</summary>
    ToCoda,
}

/// <summary>A tempo change at a position inside a measure (beats per minute, quarter note = beat).</summary>
public sealed record TempoMark(long Offset, double Bpm);

/// <summary>A written measure. Repeats and jumps are kept as written; <see cref="PlayOrder"/> resolves them.</summary>
public sealed record Measure
{
    private readonly IReadOnlyList<Note> _notes = [];
    private readonly IReadOnlyList<TempoMark> _tempoMarks = [];

    public TimeSignature TimeSignature { get; init; } = TimeSignature.FourFour;

    /// <summary>Notes, kept sorted by offset.</summary>
    public IReadOnlyList<Note> Notes
    {
        get => _notes;
        init => _notes = value.OrderBy(n => n.Offset).ToArray();
    }

    /// <summary>Tempo changes inside this measure, kept sorted by offset.</summary>
    public IReadOnlyList<TempoMark> TempoMarks
    {
        get => _tempoMarks;
        init => _tempoMarks = value.OrderBy(t => t.Offset).ToArray();
    }

    public bool RepeatStart { get; init; }

    /// <summary>0 = no repeat end; otherwise the total number of passes (2 = play twice).</summary>
    public int RepeatCount { get; init; }

    /// <summary>Alternate ending: the passes on which this measure is played (e.g. [1] or [2, 3]); null = always.</summary>
    public IReadOnlyList<int>? Volta { get; init; }

    public Marker Marker { get; init; }
    public Jump Jump { get; init; }

    [JsonIgnore]
    public long Length => TimeSignature.TicksPerMeasure;

    /// <summary>Problems that make the measure unusable, e.g. notes outside the measure. Empty if valid.</summary>
    public IEnumerable<string> Validate()
    {
        if (TimeSignature.Denominator == 0)
        {
            yield return "time signature is not set";
            yield break;
        }
        foreach (var n in Notes.Where(n => n.Offset < 0 || n.Offset >= Length))
            yield return $"note {n.Instrument} at offset {n.Offset} lies outside the measure (0..{Length - 1} ticks for {TimeSignature})";
        foreach (var t in TempoMarks)
        {
            if (t.Offset < 0 || t.Offset >= Length)
                yield return $"tempo mark at offset {t.Offset} lies outside the measure";
            if (t.Bpm is <= 0 or > 1000)
                yield return $"tempo {t.Bpm} BPM is out of range";
        }
        if (RepeatCount is 1 or < 0)
            yield return $"repeat count {RepeatCount} is invalid (0 = none, >= 2 = number of passes)";
        if (Volta is { } v && (v.Count == 0 || v.Any(p => p < 1)))
            yield return "volta passes must be >= 1";
    }
}
