namespace Drumpilot.Core.Judging;

/// <summary>
/// Wait mode (#43): the notes in chords (the notes at one tick). The current chord waits until each of its notes was hit on a
/// matching pad (<see cref="JudgingEngine"/>'s pad rules); time does not count. A hit no open note of the chord takes is Wrong.
/// </summary>
public sealed class WaitJudge
{
    private readonly List<ExpectedNote[]> _chords;
    private readonly Strictness _strictness;
    private readonly HashSet<ExpectedNote> _hit = [];
    private int _index;

    public WaitJudge(IEnumerable<ExpectedNote> notes, Strictness strictness)
    {
        _chords = notes.GroupBy(n => n.Tick).OrderBy(g => g.Key).Select(g => g.ToArray()).ToList();
        _strictness = strictness;
    }

    /// <summary>The chord waited for; null when every chord was played.</summary>
    public IReadOnlyList<ExpectedNote>? Current => _index < _chords.Count ? _chords[_index] : null;

    /// <summary>The notes of <see cref="Current"/> not hit yet.</summary>
    public IEnumerable<ExpectedNote> Open => Current?.Where(n => !_hit.Contains(n)) ?? [];

    public bool IsComplete => _index >= _chords.Count;

    /// <summary>Judges a hit: Perfect for an open note of the chord it matches (the exact pad first), else Wrong. A chord whose notes are
    /// all hit gives way to the next one.</summary>
    public Judgement Hit(PlayedHit hit)
    {
        var open = Open.Where(n => JudgingEngine.Matches(n, hit, _strictness)).OrderByDescending(n => JudgingEngine.Exact(n, hit)).FirstOrDefault();
        if (open is null)
            return new Judgement(Rating.Wrong, null, hit, null, Current is null ? JudgementReason.Extra : JudgementReason.WrongPad);
        _hit.Add(open);
        if (!Open.Any())
            _index++;
        // Lenient: the hi-hat open where it is closed (or the other way round) counts, with a warning (#48).
        return new Judgement(Rating.Perfect, open, hit, null, JudgingEngine.OpenClosedDiffers(open, hit) ? JudgementReason.HiHatOpenClosed : JudgementReason.None);
    }
}
