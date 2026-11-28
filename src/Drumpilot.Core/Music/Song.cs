namespace Drumpilot.Core.Music;

public sealed record SongMetadata(string Title, string? Artist = null)
{
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>What the exercise trains and what to look out for (#56); null for none.</summary>
    public string? Description { get; init; }
}

/// <summary>A named range of written measures, e.g. "Verse" or "Fill bar 12".</summary>
/// <param name="FirstMeasure">Index of the first written measure (inclusive).</param>
/// <param name="LastMeasure">Index of the last written measure (inclusive).</param>
public sealed record Section(string Name, int FirstMeasure, int LastMeasure);

/// <summary>A drum part: technique exercise or song. Immutable; edits create new instances (which gives undo for free).</summary>
public sealed record Song
{
    public required SongMetadata Metadata { get; init; }

    /// <summary>Tempo at the start of the song (quarter note = beat). Tempo marks in measures override it.</summary>
    public double InitialTempoBpm { get; init; } = 120;

    public IReadOnlyList<Measure> Measures { get; init; } = [];
    public IReadOnlyList<Section> Sections { get; init; } = [];

    /// <summary>
    /// The tempo as a recording plays it (#64, backing track alignment), on the played ticks; null = the notated tempo. Set for
    /// playback only, never stored: the timeline (click, drums, band, judging) then follows the recording.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public TempoMap? PlayedTempo { get; init; }

    /// <summary>Start tick of each written measure if the score were read straight through (no repeats).</summary>
    public long WrittenStartTick(int measureIndex)
    {
        long tick = 0;
        for (var i = 0; i < measureIndex; i++)
            tick += Measures[i].Length;
        return tick;
    }

    /// <summary>Problems that make the song unusable. Empty if valid.</summary>
    public IEnumerable<string> Validate()
    {
        if (InitialTempoBpm is <= 0 or > 1000)
            yield return $"initial tempo {InitialTempoBpm} BPM is out of range";
        for (var i = 0; i < Measures.Count; i++)
            foreach (var problem in Measures[i].Validate())
                yield return $"measure {i + 1}: {problem}";
        foreach (var s in Sections.Where(s => s.FirstMeasure < 0 || s.LastMeasure >= Measures.Count || s.FirstMeasure > s.LastMeasure))
            yield return $"section '{s.Name}' has an invalid measure range {s.FirstMeasure}..{s.LastMeasure}";
    }

    public IReadOnlyList<PlayedMeasure> PlayOrder() => Music.PlayOrder.Build(Measures);

    public Timeline Timeline() => new(this);
}
