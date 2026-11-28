namespace Drumpilot.Core.Music;

/// <summary>A note at its absolute position on the played timeline.</summary>
public sealed record TimedNote(Note Note, PlayedMeasure Measure, long Tick, double Seconds);

/// <summary>The song as it is played: resolved play order plus the tempo map of the played timeline.</summary>
public sealed class Timeline
{
    private readonly Song _song;

    public Timeline(Song song)
    {
        _song = song;
        Measures = song.PlayOrder();
        var changes = Measures.SelectMany(pm => song.Measures[pm.WrittenIndex].TempoMarks
            .Select(t => new TempoChange(pm.StartTick + t.Offset, t.Bpm)));
        TempoMap = song.PlayedTempo ?? new TempoMap(song.InitialTempoBpm, changes);
        TotalTicks = Measures.Count == 0 ? 0 : Measures[^1].StartTick + song.Measures[Measures[^1].WrittenIndex].Length;
    }

    public IReadOnlyList<PlayedMeasure> Measures { get; }
    public TempoMap TempoMap { get; }
    public long TotalTicks { get; }
    public double DurationSeconds => TempoMap.ToSeconds(TotalTicks);

    /// <summary>All notes in playing order.</summary>
    public IEnumerable<TimedNote> Notes()
    {
        foreach (var pm in Measures)
            foreach (var note in _song.Measures[pm.WrittenIndex].Notes)
            {
                var tick = pm.StartTick + note.Offset;
                yield return new TimedNote(note, pm, tick, TempoMap.ToSeconds(tick));
            }
    }
}
