namespace Drumpilot.Core.Music;

/// <summary>
/// A cleanup an assistant suggests for an imported song (#128): the note at <paramref name="Bar"/> (1-based, a bar of the converted
/// file) and <paramref name="Offset"/> (ticks from the bar's start) on <paramref name="Instrument"/>, and what should become of it:
/// another instrument (<paramref name="To"/>), another articulation (<paramref name="ToArticulation"/>), or nothing
/// (<paramref name="Remove"/>). <paramref name="Confidence"/> is 0–1; below <see cref="ProposalFrom"/> it is only a flag.
/// </summary>
public sealed record NoteSuggestion(int Bar, int Offset, DrumInstrument Instrument, DrumInstrument? To, Articulation? ToArticulation, bool Remove,
    string Reason, double Confidence)
{
    /// <summary>Below this confidence a suggestion points at a note without proposing a change (owner decision, #128).</summary>
    public const double ProposalFrom = 0.5;

    /// <summary>Only a flag: too unsure, or no change given.</summary>
    public bool IsFlagOnly => Confidence < ProposalFrom || (To is null && ToArticulation is null && !Remove);

    /// <summary>The note it is about in <paramref name="song"/>, or null when the bar has no such note (any more).</summary>
    public Note? Find(Song song) =>
        Bar >= 1 && Bar <= song.Measures.Count
            ? song.Measures[Bar - 1].Notes.FirstOrDefault(n => n.Offset == Offset && n.Instrument == Instrument)
            : null;

    /// <summary>
    /// The song with these suggestions applied, in order; flags and suggestions whose note is not there are left out. A change that would
    /// put a second note on the same instrument and position keeps the first.
    /// </summary>
    public static Song Apply(Song song, IEnumerable<NoteSuggestion> accepted)
    {
        var measures = song.Measures.ToList();
        foreach (var s in accepted.Where(s => !s.IsFlagOnly))
        {
            if (s.Find(song with { Measures = measures }) is not { } note)
                continue;
            var bar = measures[s.Bar - 1];
            var notes = bar.Notes.ToList();
            notes.Remove(note);
            if (!s.Remove)
            {
                var changed = note with { Instrument = s.To ?? note.Instrument, Articulation = s.ToArticulation ?? note.Articulation };
                if (changed.Instrument != note.Instrument && changed.Instrument.IsFoot())
                    changed = changed with { Sticking = Sticking.None }; // a foot has no hand
                if (notes.Any(n => n.Offset == changed.Offset && n.Instrument == changed.Instrument))
                    continue; // already there: the change would double it
                notes.Add(changed);
            }
            measures[s.Bar - 1] = bar with { Notes = [.. notes.OrderBy(n => n.Offset).ThenBy(n => n.Instrument)] };
        }
        return song with { Measures = measures };
    }
}
