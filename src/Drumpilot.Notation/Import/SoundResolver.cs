namespace Drumpilot.Notation.Import;

/// <summary>
/// Decides what happens to a drum sound without a General MIDI voice, the same for every format (#36): the player's choice
/// first (this review or remembered, #122), then the defaults (<see cref="GeneralMidiDrums.Substitute"/>), otherwise it is unmapped and left out. Keeps the counts
/// for the review.
/// </summary>
internal sealed class SoundResolver(IReadOnlyDictionary<int, DrumSound?> choices, bool mainTrack)
{
    private readonly Dictionary<int, int> _unmapped = [];
    private readonly Dictionary<int, (int Notes, DrumSound? Sound)> _assigned = [];

    public int Ignored { get; private set; }

    public DrumSound? Resolve(int key)
    {
        // Chosen (in this review or remembered, #122) or defaulted sounds are listed with their voice, so the review can show them.
        var (known, sound) = choices.TryGetValue(key, out var chosen) ? (true, chosen) : GeneralMidiDrums.Substitute(key, mainTrack);
        if (known)
        {
            _assigned[key] = (_assigned.GetValueOrDefault(key).Notes + 1, sound);
            if (sound is null)
                Ignored++;
            return sound;
        }
        _unmapped[key] = _unmapped.GetValueOrDefault(key) + 1;
        return null;
    }

    public IReadOnlyList<UnmappedSound> Unmapped =>
        _unmapped.Select(u => new UnmappedSound(u.Key, NameOf(u.Key), u.Value)).OrderByDescending(u => u.Notes).ToList();

    public IReadOnlyList<AssignedSound> Assigned =>
        _assigned.Select(a => new AssignedSound(a.Key, NameOf(a.Key), a.Value.Notes, a.Value.Sound)).OrderByDescending(a => a.Notes).ToList();

    public static string NameOf(int key) => key < 0 ? "No sound" : GeneralMidiDrums.Name(key);
}
