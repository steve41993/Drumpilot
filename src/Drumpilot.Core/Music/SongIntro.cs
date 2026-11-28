namespace Drumpilot.Core.Music;

/// <summary>
/// The drumless intro of an imported song (#142): the bars the import left out before the first drum hit. With a backing track they
/// play again before the song (empty, with their time signatures, tempi, repeats and sections), so the recording and the band can be
/// lined up from its very start.
/// </summary>
public static class SongIntro
{
    /// <summary>The song with <paramref name="intro"/>'s bars before it; the song's own tempo comes back at its first bar.</summary>
    public static Song Prepend(Song song, Song intro)
    {
        if (intro.Measures.Count == 0)
            return song;
        var count = intro.Measures.Count;
        var measures = song.Measures.ToList();
        if (measures.Count > 0 && !measures[0].TempoMarks.Any(t => t.Offset == 0)
            && Math.Abs(EndTempo(intro) - song.InitialTempoBpm) > 1e-9)
            measures[0] = measures[0] with { TempoMarks = [new TempoMark(0, song.InitialTempoBpm), .. measures[0].TempoMarks] };
        return song with
        {
            InitialTempoBpm = intro.InitialTempoBpm,
            Measures = [.. intro.Measures.Select(m => m with { Notes = [] }), .. measures],
            Sections =
            [
                .. intro.Sections.Where(s => s.FirstMeasure < count).Select(s => s with { LastMeasure = Math.Min(s.LastMeasure, count - 1) }),
                .. song.Sections.Select(s => s with { FirstMeasure = s.FirstMeasure + count, LastMeasure = s.LastMeasure + count }),
            ],
        };
    }

    /// <summary>How many bars the intro plays (with its repeats) and how long it lasts at <paramref name="speed"/> (1 = as written).</summary>
    public static (int PlayedBars, double Ms) Length(Song intro, double speed = 1)
    {
        var timeline = new Timeline(intro);
        return (timeline.Measures.Count, timeline.TempoMap.ToSeconds(timeline.TotalTicks) * 1000 / (speed > 0 ? speed : 1));
    }

    private static double EndTempo(Song intro) =>
        intro.Measures.SelectMany(m => m.TempoMarks).LastOrDefault()?.Bpm ?? intro.InitialTempoBpm;
}
