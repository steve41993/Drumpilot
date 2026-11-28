namespace Drumpilot.Core.Music;

/// <summary>A bar pinned to the recording (#64): the played bar (0-based, in play order) starts at this time of the audio file.</summary>
public sealed record BackingAnchor(int Bar, double AudioMs);

/// <summary>How a song lines up with its recording: where the song starts in the audio, and the tempo the recording plays (null = notated).</summary>
public sealed record AlignmentResult(double OffsetMs, TempoMap? Tempo)
{
    /// <summary>The time of the audio file at a tick of the song (on <paramref name="notated"/> when the recording's tempo is not set).</summary>
    public double AudioMsAt(double tick, TempoMap notated) => OffsetMs + (Tempo ?? notated).ToSeconds(tick) * 1000;
}

/// <summary>
/// Backing track alignment (#64). Owner: the backing tracks are recordings, which drift in tempo, so an offset alone is not enough.
/// Bars are pinned to the audio (anchors): between two anchors the song plays at the notated tempo scaled so its bars last exactly as
/// long as in the recording (tempo changes in between keep their proportion). Before the first and after the last anchor the song
/// plays at the relative <c>speed</c> (#139: the whole song is sped up or slowed down until its end lines up). One anchor sets
/// where the song starts; none keeps the offset given.
/// </summary>
public static class BackingAlignment
{
    /// <param name="speed">The song's tempo against the notated one outside the pinned stretches (1 = as written).</param>
    public static AlignmentResult Of(Timeline notated, IReadOnlyList<BackingAnchor> anchors, double offsetMs = 0, double speed = 1)
    {
        var map = notated.TempoMap;
        speed = speed > 0 ? speed : 1;
        var steady = Math.Abs(speed - 1) < 1e-12 ? null : map.Scaled(speed);
        var measures = notated.Measures;
        double Seconds(int bar) => map.ToSeconds(measures[bar].StartTick);

        // Valid anchors in bar order whose times go forward (a later bar never starts earlier in the audio).
        var pins = new List<BackingAnchor>();
        foreach (var anchor in anchors.Where(a => a.Bar >= 0 && a.Bar < measures.Count).GroupBy(a => a.Bar).Select(g => g.Last()).OrderBy(a => a.Bar))
            if (pins.Count == 0 || anchor.AudioMs > pins[^1].AudioMs)
                pins.Add(anchor);
        if (pins.Count == 0)
            return new AlignmentResult(offsetMs, steady);
        if (pins.Count == 1)
            return new AlignmentResult(pins[0].AudioMs - (steady ?? map).ToSeconds(measures[pins[0].Bar].StartTick) * 1000, steady);

        // The ratio recording / notation per stretch between anchors (> 1: the recording is slower).
        var bounds = pins.Select(p => measures[p.Bar].StartTick).ToList();
        var ratios = pins.Zip(pins.Skip(1), (a, b) => (b.AudioMs - a.AudioMs) / 1000 / (Seconds(b.Bar) - Seconds(a.Bar))).ToList();
        double RatioAt(long tick)
        {
            var segment = bounds.FindLastIndex(b => b <= tick);
            return segment >= 0 && segment < ratios.Count ? ratios[segment] : 1 / speed;
        }

        var ticks = map.Changes.Select(c => c.Tick).Concat(bounds).Where(t => t > 0).Distinct().Order();
        var tempo = new TempoMap(map.TempoAt(0) / RatioAt(0), ticks.Select(t => new TempoChange(t, map.TempoAt(t) / RatioAt(t))));
        return new AlignmentResult(pins[0].AudioMs - tempo.ToSeconds(bounds[0]) * 1000, tempo);
    }
}
