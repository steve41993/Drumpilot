namespace Drumpilot.Core.Music;

/// <summary>
/// A part of a song as an exercise of its own (#55): written bars <c>first</c>–<c>last</c> (0-based), played straight through. Repeats,
/// voltas, jumps and markers are left out (the exercise is looped in practice anyway); the tempo is the song's at the first bar, and the
/// sections within the bars are kept.
/// </summary>
public static class SongExcerpt
{
    public static Song Of(Song song, int first, int last, string title)
    {
        if (song.Measures.Count == 0)
            throw new ArgumentException("The song has no bars.", nameof(song));
        first = Math.Clamp(first, 0, song.Measures.Count - 1);
        last = Math.Clamp(last, first, song.Measures.Count - 1);
        var bpm = TempoAt(song, first);
        var measures = song.Measures.Skip(first).Take(last - first + 1)
            .Select(m => m with { RepeatStart = false, RepeatCount = 0, Volta = null, Jump = Jump.None, Marker = Marker.None })
            .ToList();
        return song with
        {
            Metadata = song.Metadata with { Title = title },
            InitialTempoBpm = bpm,
            Measures = measures,
            Sections = song.Sections.Where(s => s.FirstMeasure >= first && s.LastMeasure <= last)
                .Select(s => s with { FirstMeasure = s.FirstMeasure - first, LastMeasure = s.LastMeasure - first }).ToList(),
        };
    }

    /// <summary>The tempo at the start of written bar <paramref name="first"/> (the last tempo mark before it, else the song's).</summary>
    public static double TempoAt(Song song, int first) =>
        song.Measures.Take(Math.Max(0, first)).SelectMany(m => m.TempoMarks).LastOrDefault()?.Bpm ?? song.InitialTempoBpm;
}
