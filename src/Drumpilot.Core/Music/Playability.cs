namespace Drumpilot.Core.Music;

/// <summary>Why the notes at one position of a song cannot (or can hardly) be played on a kit (#127).</summary>
public enum ClusterProblem
{
    /// <summary>More than two notes for the hands at once (the feet only play the kick and the hi-hat pedal): more than four limbs.</summary>
    TooManyLimbs,

    /// <summary>Two or more cymbals other than the hi-hat at once (crash, china, splash, ride): typical of tabs written by guitarists.</summary>
    StackedCymbals,
}

/// <summary>The notes at one position of a written measure that a drummer cannot (or can hardly) play together.</summary>
public sealed record UnplayableCluster(int MeasureIndex, long Offset, IReadOnlyList<DrumInstrument> Instruments, ClusterProblem Problem);

/// <summary>
/// Checks a song for note clusters a drummer cannot play (#127, shown in the import review): tabs written by guitarists may stack
/// notes that need more than four limbs, or several cymbals at once. Detection only; the notes stay as they are.
/// </summary>
public static class Playability
{
    /// <summary>Played with a foot: the right foot plays the kick, the left foot the hi-hat pedal or the second kick; every other instrument needs a hand.</summary>
    public static bool IsFoot(this DrumInstrument instrument) => instrument is DrumInstrument.Kick or DrumInstrument.Kick2 or DrumInstrument.HiHatPedal;

    /// <summary>A cymbal other than the hi-hat.</summary>
    public static bool IsCymbal(this DrumInstrument instrument) =>
        instrument is DrumInstrument.Crash1 or DrumInstrument.Crash2 or DrumInstrument.China or DrumInstrument.Splash or DrumInstrument.Ride;

    /// <summary>Every position (written measure, offset) whose notes need more than four limbs or stack cymbals, in song order.</summary>
    public static IReadOnlyList<UnplayableCluster> Check(Song song)
    {
        var clusters = new List<UnplayableCluster>();
        for (var m = 0; m < song.Measures.Count; m++)
            foreach (var chord in song.Measures[m].Notes.GroupBy(n => n.Offset).OrderBy(g => g.Key))
            {
                // The same instrument twice at one position (e.g. two zones of one pad) is still one hand.
                var instruments = chord.Select(n => n.Instrument).Distinct().OrderBy(i => i).ToList();
                var hands = instruments.Count(i => !i.IsFoot());
                var problem = hands > 2 ? ClusterProblem.TooManyLimbs
                    : instruments.Count(i => i.IsCymbal()) >= 2 ? ClusterProblem.StackedCymbals
                    : (ClusterProblem?)null;
                if (problem is { } p)
                    clusters.Add(new UnplayableCluster(m, chord.Key, instruments, p));
            }
        return clusters;
    }
}
