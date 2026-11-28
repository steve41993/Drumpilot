using Drumpilot.Core.Music;

namespace Drumpilot.Core.Judging;

/// <summary>Ratings of docs/judging.md.</summary>
public enum Rating
{
    Perfect,
    Early,
    Late,

    /// <summary>A note without a good enough hit: not played, or hit beyond the hit window (but before "missed beyond").</summary>
    Missed,

    /// <summary>A hit that matches no note: wrong pad, extra hit, or a pad the mapping does not know.</summary>
    Wrong,

    /// <summary>A grace note of a flam or drag, or a stroke of a buzz roll (#50): part of its ornament note, not rated on its own.</summary>
    Stroke,

    /// <summary>The outcome of an ornament (#50, <see cref="Judgement.Ornament"/>), reported once its strokes are known: a separate score
    /// dimension, the main note keeps its timing rating.</summary>
    Ornament,
}

/// <summary>Why a note was missed or a hit is wrong.</summary>
public enum JudgementReason
{
    None,

    /// <summary>Missed: no hit came.</summary>
    NotPlayed,

    /// <summary>Missed: the hit came, but outside the hit window.</summary>
    TooFar,

    /// <summary>Wrong: another pad than the notes near it.</summary>
    WrongPad,

    /// <summary>Wrong: no note near it.</summary>
    Extra,

    /// <summary>Wrong under strict judging (#47): the right instrument group, but not the notated pad or zone (crash 2 for crash 1, rim
    /// for head). Lenient judging would have taken it.</summary>
    WrongZone,

    /// <summary>The hi-hat played open where it is notated closed, or the other way round (#48, the pedal at the hit): under strict
    /// judging the hit is Wrong for this reason; under lenient judging the hit counts, and the reason stays on it as a warning.</summary>
    HiHatOpenClosed,
}

/// <summary>Lenient: the same instrument group counts (songs). Strict: exact instrument and zone (technique).</summary>
public enum Strictness
{
    Lenient,
    Strict,
}

/// <summary>The difficulty presets of docs/judging.md (#31); Custom uses the player's own windows.</summary>
public enum Difficulty
{
    Easy,
    Normal,
    Hard,
    Pro,
    Custom,
}

/// <summary>
/// Timing windows in ms, independent of tempo (ADR-0004): within ±<see cref="PerfectMs"/> Perfect, within ±<see cref="HitMs"/>
/// Early/Late, up to <see cref="MissedBeyondMs"/> the hit still belongs to the note (rated Missed, not counted as an extra hit).
/// </summary>
public sealed record JudgingSettings(double PerfectMs, double HitMs, double MissedBeyondMs, Strictness Strictness = Strictness.Lenient)
{
    /// <summary>Windows are capped at this share of the distance to the previous / next note of the same instrument group.</summary>
    public const double CapShare = 0.45;

    /// <summary>Notes of one group closer than this count as simultaneous (a chord); they do not cap each other.</summary>
    public const double ChordMs = 5;

    public static JudgingSettings Easy { get; } = new(55, 95, 155);
    public static JudgingSettings Normal { get; } = new(40, 65, 125);
    public static JudgingSettings Hard { get; } = new(25, 45, 95);
    public static JudgingSettings Pro { get; } = new(15, 30, 65);

    /// <summary>The windows of a preset; <see cref="Difficulty.Custom"/> has none of its own (null).</summary>
    public static JudgingSettings? Of(Difficulty difficulty) => difficulty switch
    {
        Difficulty.Easy => Easy,
        Difficulty.Normal => Normal,
        Difficulty.Hard => Hard,
        Difficulty.Pro => Pro,
        _ => null,
    };
}

/// <summary>A notated note at its time on the transport (ms from tick 0, at the practice tempo).</summary>
public sealed record ExpectedNote(int Id, double TimeMs, DrumInstrument Instrument, Zone Zone = Zone.Default,
    Articulation Articulation = Articulation.None, long Tick = 0)
{
    /// <summary>The timeline note behind it (for showing the judgement on the page); null for notes built by hand.</summary>
    public TimedNote? Source { get; init; }

    /// <summary>The notated dynamic (accent, ghost or normal), judged by contrast (#49).</summary>
    public Dynamic Dynamic { get; init; }

    /// <summary>The played bar (index in play order): the dynamics reference takes the normal hits within ±1 bar (#49).</summary>
    public int Bar { get; init; }

    /// <summary>The length of an 8th at the note in ms (at the practice tempo): a buzz roll needs 3 strokes per 8th (#50); 0 = unknown.</summary>
    public double EighthMs { get; init; }

    /// <summary>The notes of <paramref name="timeline"/> between two ticks, timed with <paramref name="tempoMap"/> (the song's or a scaled one).
    /// Ids count from <paramref name="firstId"/>, so loop rounds can be told apart.</summary>
    public static IReadOnlyList<ExpectedNote> From(Timeline timeline, TempoMap tempoMap, long fromTick = 0, long? untilTick = null, int firstId = 0)
    {
        var id = firstId;
        return timeline.Notes().Where(n => n.Tick >= fromTick && (untilTick is null || n.Tick < untilTick))
            .Select(n => new ExpectedNote(id++, tempoMap.ToSeconds(n.Tick) * 1000, n.Note.Instrument, n.Note.Zone, n.Note.Articulation, n.Tick)
            {
                Source = n, Dynamic = n.Note.Dynamic, Bar = n.Measure.PlayedIndex,
                EighthMs = (tempoMap.ToSeconds(n.Tick + Ticks.PerQuarter / 2) - tempoMap.ToSeconds(n.Tick)) * 1000,
            })
            .ToList();
    }
}

/// <summary>A played hit after mapping and latency compensation; <see cref="Instrument"/> null = a pad the mapping does not know.</summary>
public sealed record PlayedHit(double TimeMs, DrumInstrument? Instrument, Zone Zone = Zone.Default, int Velocity = 100,
    Articulation Articulation = Articulation.None)
{
    /// <summary>The MIDI note the module sent (stored with the run, #57); null when not from a kit.</summary>
    public int? MidiNote { get; init; }

    /// <summary>#77: a hi-hat hit from a pedal calibrated for half-open: open, half-open and closed are judged as three levels.</summary>
    public bool HiHatThreeLevels { get; init; }
}

/// <summary>
/// One result: a rated note (with its hit, if any) or a wrong hit. <see cref="OffsetMs"/> is hit − note (negative = early)
/// for every hit that belongs to a note, whatever its rating.
/// </summary>
public sealed record Judgement(Rating Rating, ExpectedNote? Note, PlayedHit? Hit, double? OffsetMs, JudgementReason Reason = JudgementReason.None)
{
    public bool IsHit => Rating is Rating.Perfect or Rating.Early or Rating.Late;

    /// <summary>A note's rating (Perfect, Early, Late, Missed): not a wrong hit, ornament stroke or ornament outcome.</summary>
    public bool IsNoteRating => Rating is Rating.Perfect or Rating.Early or Rating.Late or Rating.Missed;

    /// <summary>The outcome of an ornament (<see cref="Rating.Ornament"/> only, #50).</summary>
    public OrnamentOutcome? Ornament { get; init; }
}

public enum OrnamentKind
{
    Flam,
    Drag,
    Buzz,
}

/// <summary>
/// How an ornament was played (#50, docs/judging.md#ornaments-m6): <paramref name="Strokes"/> grace notes (flam, drag) or strokes
/// including the main hit (buzz) against <paramref name="Needed"/>; <paramref name="SpacingMs"/> how far the first grace note came before
/// the main hit (flam, drag).
/// </summary>
public sealed record OrnamentOutcome(OrnamentKind Kind, bool IsCorrect, int Strokes, int Needed, double? SpacingMs = null);

/// <summary>The ornament windows of docs/judging.md: grace notes 15–60 ms (flam) or 15–90 ms (drag) before the main hit; a buzz roll needs
/// <see cref="BuzzPerEighth"/> strokes per 8th of its span.</summary>
public static class OrnamentRules
{
    public const double GraceMinMs = 15;
    public const double FlamMaxMs = 60;
    public const double DragMaxMs = 90;
    public const double BuzzPerEighth = 3;

    /// <summary>The ornament of a note, if any (flam before drag before buzz).</summary>
    public static OrnamentKind? Of(ExpectedNote note) =>
        note.Articulation.HasFlag(Articulation.Flam) ? OrnamentKind.Flam
        : note.Articulation.HasFlag(Articulation.Drag) ? OrnamentKind.Drag
        : note.Articulation.HasFlag(Articulation.Buzz) ? OrnamentKind.Buzz
        : null;

    /// <summary>Grace notes a flam or drag needs.</summary>
    public static int Graces(OrnamentKind kind) => kind switch { OrnamentKind.Flam => 1, OrnamentKind.Drag => 2, _ => 0 };
}

/// <summary>
/// Judging engine v1 (#27, docs/judging.md): matches each hit to the nearest unmatched note of the right pad within that note's
/// windows, rates it, and reports notes whose window passed without a hit. Windows are capped at 45 % of the distance to the
/// neighbouring notes of the same instrument group, so fast 16ths never compete for one hit. Chord notes are matched
/// independently per instrument; the ≈ 2.5 ms a module spreads them over is just part of each note's offset.
/// Ornaments (#50): the grace notes of a flam or drag and the strokes of a buzz roll are taken as <see cref="Rating.Stroke"/>, not as
/// the main hit or as wrong hits; each ornament's outcome is reported as a <see cref="Rating.Ornament"/> judgement.
/// Not thread-safe: feed it from one thread (hits in arrival order, <see cref="Advance"/> with the current time).
/// </summary>
public sealed class JudgingEngine
{
    private Slot[] _slots;
    private readonly JudgingSettings _settings;
    private int _firstOpen; // all slots before it are decided
    private readonly Dictionary<ExpectedNote, OrnamentState> _ornaments = []; // survives Extend (loop rounds)
    private readonly List<Judgement> _outcomes = []; // ornament outcomes, reported with the next Advance

    public JudgingEngine(IEnumerable<ExpectedNote> notes, JudgingSettings settings)
    {
        _settings = settings;
        _slots = Slots(notes.OrderBy(n => n.TimeMs).ToArray(), []);
    }

    /// <summary>
    /// Adds the next notes (the next round of a loop, #41); decided notes before <paramref name="forgetBeforeMs"/> are dropped (unless
    /// their ornament is still open). The windows are capped again with the new neighbours; what is decided stays decided.
    /// </summary>
    public void Extend(IEnumerable<ExpectedNote> notes, double forgetBeforeMs)
    {
        var kept = _slots.Where(s => !s.Done || s.Note.TimeMs >= forgetBeforeMs || s.Ornament is { Reported: false }).ToArray();
        var done = kept.Where(s => s.Done).Select(s => s.Note).ToHashSet();
        _slots = Slots(kept.Select(s => s.Note).Concat(notes).OrderBy(n => n.TimeMs).ToArray(), done);
        _firstOpen = 0;
        SkipDecided();
    }

    private Slot[] Slots(ExpectedNote[] sorted, HashSet<ExpectedNote> done)
    {
        var caps = Caps(sorted);
        return sorted.Select((n, i) => new Slot(n, caps[i].Early, caps[i].Late, caps[i].NextMs)
        {
            Done = done.Contains(n),
            Ornament = OrnamentFor(n),
        }).ToArray();
    }

    private OrnamentState? OrnamentFor(ExpectedNote note)
    {
        if (OrnamentRules.Of(note) is not { } kind)
            return null;
        if (!_ornaments.TryGetValue(note, out var state))
            _ornaments[note] = state = new OrnamentState(kind);
        return state;
    }

    public JudgingSettings Settings => _settings;

    public IReadOnlyList<ExpectedNote> Notes => _slots.Select(s => s.Note).ToList();

    /// <summary>All notes are decided (hit or missed).</summary>
    public bool IsComplete => _slots.All(s => s.Done);

    /// <summary>The notes decided so far (hit or missed), in time order.</summary>
    public IEnumerable<ExpectedNote> DecidedNotes => _slots.Where(s => s.Done).Select(s => s.Note);

    /// <summary>Judges one hit: a rating for the note it belongs to, a stroke of an ornament, or Wrong.</summary>
    public Judgement Hit(PlayedHit hit)
    {
        Slot? best = null;
        var wrongPad = false;
        var wrongZone = false; // strict: a note of the hit's group was there, but another pad or zone
        var openClosed = false; // strict: the hi-hat note was there, but open where it is closed or the other way round
        for (var i = _firstOpen; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot.Note.TimeMs - _settings.MissedBeyondMs > hit.TimeMs)
                break; // sorted: no later window can reach back to the hit
            if (slot.Done || hit.TimeMs < slot.Note.TimeMs - slot.EarlyCap(_settings.MissedBeyondMs)
                || hit.TimeMs > slot.Note.TimeMs + slot.LateCap(_settings.MissedBeyondMs))
                continue;
            if (!Matches(slot.Note, hit))
            {
                wrongPad = true;
                wrongZone |= Matches(slot.Note, hit, Strictness.Lenient);
                openClosed |= Exact(slot.Note, hit) && OpenClosedDiffers(slot.Note, hit);
                continue;
            }
            if (best is null || Better(slot, best, hit))
                best = slot;
        }

        // A grace note: a hit clearly before a flam or drag that still needs its grace notes (#50). If no main hit follows, the last
        // grace note becomes the main hit when the window has passed (Advance).
        if (best is { Ornament: { Main: null } graced } && OrnamentRules.Graces(graced.Kind) > graced.Graces.Count
            && hit.TimeMs <= best.Note.TimeMs - OrnamentRules.GraceMinMs)
        {
            graced.Graces.Add(hit);
            return new Judgement(Rating.Stroke, best.Note, hit, hit.TimeMs - best.Note.TimeMs);
        }

        var rated = best is null ? null : Rate(best, hit);
        // A stroke of a buzz roll: a hit of its group after its main hit and within its span that no note takes for a real hit (#50).
        if (rated is null or { Rating: Rating.Missed } && BuzzAt(hit) is { } buzz)
        {
            buzz.Ornament!.Strokes++;
            return new Judgement(Rating.Stroke, buzz.Note, hit, hit.TimeMs - buzz.Note.TimeMs);
        }
        if (best is null)
            return new Judgement(Rating.Wrong, null, hit, null,
                openClosed ? JudgementReason.HiHatOpenClosed : wrongZone ? JudgementReason.WrongZone : wrongPad ? JudgementReason.WrongPad : JudgementReason.Extra);

        best.Done = true;
        SkipDecided();
        if (best.Ornament is { } ornament)
        {
            ornament.Main = hit;
            ornament.Strokes++;
            if (ornament.Kind != OrnamentKind.Buzz)
                Report(best); // flam or drag: the grace notes came before
        }
        return rated!;
    }

    // The rating of a hit on a note (the windows capped by the neighbours).
    private Judgement Rate(Slot slot, PlayedHit hit)
    {
        var offset = hit.TimeMs - slot.Note.TimeMs;
        var early = offset < 0;
        var size = Math.Abs(offset);
        var rating = size <= Window(slot, _settings.PerfectMs, early) ? Rating.Perfect
            : size <= Window(slot, _settings.HitMs, early) ? (early ? Rating.Early : Rating.Late)
            : Rating.Missed;
        return new Judgement(rating, slot.Note, hit, offset, rating == Rating.Missed ? JudgementReason.TooFar
            : OpenClosedDiffers(slot.Note, hit) ? JudgementReason.HiHatOpenClosed : JudgementReason.None); // lenient: a warning (#48)
    }

    // The buzz roll whose span the hit falls in (after its main hit, same group), if any.
    private Slot? BuzzAt(PlayedHit hit) =>
        _slots.FirstOrDefault(s => s.Ornament is { Kind: OrnamentKind.Buzz, Main: { } main, Reported: false }
                                   && hit.TimeMs > main.TimeMs && hit.TimeMs < s.Note.TimeMs + BuzzSpan(s)
                                   && Matches(s.Note, hit, Strictness.Lenient));

    // The span of a buzz roll: until the next note of its group, else a quarter.
    private static double BuzzSpan(Slot slot) =>
        double.IsFinite(slot.NextMs) ? slot.NextMs : slot.Note.EighthMs > 0 ? 2 * slot.Note.EighthMs : 500;

    /// <summary>
    /// Notes whose window has passed by <paramref name="nowMs"/> without a hit: Missed (or, for a flam or drag with an early grace
    /// note and no main hit, that hit as the main one). Ornament outcomes that are known by now come with them.
    /// </summary>
    public IReadOnlyList<Judgement> Advance(double nowMs)
    {
        List<Judgement>? results = null;
        for (var i = _firstOpen; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot.Note.TimeMs > nowMs)
                break;
            if (slot.Done || nowMs <= slot.Note.TimeMs + slot.LateCap(_settings.MissedBeyondMs))
                continue;
            slot.Done = true;
            if (slot.Ornament is { Main: null, Graces.Count: > 0 } ornament)
            {
                // The early hit was the main one after all; the ornament lacks its grace note.
                var main = ornament.Graces[^1];
                ornament.Graces.RemoveAt(ornament.Graces.Count - 1);
                ornament.Main = main;
                ornament.Strokes++;
                (results ??= []).Add(Rate(slot, main));
                Report(slot);
                continue;
            }
            if (slot.Ornament is { } missed)
                missed.Reported = true; // not played: nothing to say about its ornament
            (results ??= []).Add(new Judgement(Rating.Missed, slot.Note, null, null, JudgementReason.NotPlayed));
        }
        // Buzz rolls whose span is over.
        foreach (var slot in _slots.Where(s => s.Ornament is { Kind: OrnamentKind.Buzz, Main: not null, Reported: false }
                                               && nowMs >= s.Note.TimeMs + BuzzSpan(s)))
            Report(slot);
        SkipDecided();
        if (_outcomes.Count > 0)
        {
            (results ??= []).AddRange(_outcomes);
            _outcomes.Clear();
        }
        return results ?? (IReadOnlyList<Judgement>)[];
    }

    // The outcome of an ornament whose strokes are known (docs/judging.md#ornaments-m6), reported with the next Advance.
    private void Report(Slot slot)
    {
        var o = slot.Ornament!;
        o.Reported = true;
        OrnamentOutcome outcome;
        if (o.Kind == OrnamentKind.Buzz)
        {
            var needed = slot.Note.EighthMs > 0 ? Math.Max(2, (int)Math.Round(OrnamentRules.BuzzPerEighth * BuzzSpan(slot) / slot.Note.EighthMs)) : 3;
            outcome = new OrnamentOutcome(o.Kind, o.Strokes >= needed, o.Strokes, needed);
        }
        else
        {
            var needed = OrnamentRules.Graces(o.Kind);
            var max = o.Kind == OrnamentKind.Flam ? OrnamentRules.FlamMaxMs : OrnamentRules.DragMaxMs;
            var before = o.Graces.Select(g => o.Main!.TimeMs - g.TimeMs).ToList();
            var spacing = before.Count > 0 ? before.Max() : (double?)null;
            var correct = before.Count >= needed && before.All(b => b >= OrnamentRules.GraceMinMs && b <= max);
            outcome = new OrnamentOutcome(o.Kind, correct, before.Count, needed, spacing);
        }
        _outcomes.Add(new Judgement(Rating.Ornament, slot.Note, null, null) { Ornament = outcome });
    }

    /// <summary>Ends the run: every undecided note is Missed, every open ornament is reported.</summary>
    public IReadOnlyList<Judgement> Finish() => Advance(double.PositiveInfinity);

    private bool Matches(ExpectedNote note, PlayedHit hit) => Matches(note, hit, _settings.Strictness);

    /// <summary>The hit is on a pad this note can be played with: the exact zone (strict) or the instrument group (lenient).</summary>
    internal static bool Matches(ExpectedNote note, PlayedHit hit, Strictness strictness) => hit.Instrument is { } instrument && (strictness == Strictness.Strict
        ? SamePad(instrument, note.Instrument) && hit.Zone == note.Zone && !OpenClosedDiffers(note, hit)
        : instrument.Group() == note.Instrument.Group());

    /// <summary>Open (or half-open, which counts as open, docs/judging.md#hi-hat-m6) on the hi-hat: notated, or played with the pedal up.</summary>
    public static bool IsOpen(Articulation articulation) => (articulation & (Articulation.Open | Articulation.HalfOpen)) != 0;

    /// <summary>
    /// A hi-hat hit on a hi-hat note, open where the note is closed or the other way round (#48). The pedal note itself is not
    /// concerned (a chick or splash is its own note). For a hit from a pedal calibrated for half-open (#77,
    /// <see cref="PlayedHit.HiHatThreeLevels"/>) the three levels must match (half-open is its own level); otherwise half-open counts as
    /// open, as before.
    /// </summary>
    public static bool OpenClosedDiffers(ExpectedNote note, PlayedHit hit)
    {
        if (note.Instrument != DrumInstrument.HiHat || hit.Instrument != DrumInstrument.HiHat)
            return false;
        return hit.HiHatThreeLevels ? HiHatLevel(note.Articulation) != HiHatLevel(hit.Articulation) : IsOpen(note.Articulation) != IsOpen(hit.Articulation);
    }

    /// <summary>0 closed, 1 half-open, 2 open (#77).</summary>
    public static int HiHatLevel(Articulation articulation) =>
        articulation.HasFlag(Articulation.Open) ? 2 : articulation.HasFlag(Articulation.HalfOpen) ? 1 : 0;

    // Prefers the exact instrument and zone (lenient: a crash 2 hit on a crash 1 + crash 2 chord), then the smaller offset.
    private static bool Better(Slot candidate, Slot best, PlayedHit hit)
    {
        var exact = Exact(candidate.Note, hit);
        if (exact != Exact(best.Note, hit))
            return exact;
        return Math.Abs(hit.TimeMs - candidate.Note.TimeMs) < Math.Abs(hit.TimeMs - best.Note.TimeMs);
    }

    internal static bool Exact(ExpectedNote note, PlayedHit hit) => hit.Instrument is { } instrument && SamePad(instrument, note.Instrument) && hit.Zone == note.Zone;

    /// <summary>The same pad, also when strict: the second kick (left foot) usually plays the same trigger as the first (a double pedal).</summary>
    public static bool SamePad(DrumInstrument played, DrumInstrument written) =>
        played == written || (played is DrumInstrument.Kick or DrumInstrument.Kick2 && written is DrumInstrument.Kick or DrumInstrument.Kick2);

    private static double Window(Slot slot, double window, bool early) => early ? slot.EarlyCap(window) : slot.LateCap(window);

    // Per note: the cap share of the distance to the previous and next note of its group at a different time (infinite if none), and
    // that next distance itself (a buzz roll's span).
    private static (double Early, double Late, double NextMs)[] Caps(ExpectedNote[] sorted)
    {
        var caps = new (double Early, double Late, double NextMs)[sorted.Length];
        foreach (var group in Enumerable.Range(0, sorted.Length).GroupBy(i => sorted[i].Instrument.Group()))
        {
            var members = group.ToArray(); // indices in time order
            for (var k = 0; k < members.Length; k++)
            {
                var time = sorted[members[k]].TimeMs;
                var previous = double.PositiveInfinity;
                for (var j = k - 1; j >= 0; j--)
                    if (time - sorted[members[j]].TimeMs > JudgingSettings.ChordMs)
                    {
                        previous = time - sorted[members[j]].TimeMs;
                        break;
                    }
                var next = double.PositiveInfinity;
                for (var j = k + 1; j < members.Length; j++)
                    if (sorted[members[j]].TimeMs - time > JudgingSettings.ChordMs)
                    {
                        next = sorted[members[j]].TimeMs - time;
                        break;
                    }
                caps[members[k]] = (previous * JudgingSettings.CapShare, next * JudgingSettings.CapShare, next);
            }
        }
        return caps;
    }

    private void SkipDecided()
    {
        while (_firstOpen < _slots.Length && _slots[_firstOpen].Done)
            _firstOpen++;
    }

    private sealed class Slot(ExpectedNote note, double earlyCap, double lateCap, double nextMs)
    {
        public ExpectedNote Note { get; } = note;
        public bool Done { get; set; }
        public double NextMs { get; } = nextMs;
        public OrnamentState? Ornament { get; init; }
        public double EarlyCap(double window) => Math.Min(window, earlyCap);
        public double LateCap(double window) => Math.Min(window, lateCap);
    }

    // What has been played of a note's ornament so far.
    private sealed class OrnamentState(OrnamentKind kind)
    {
        public OrnamentKind Kind { get; } = kind;
        public List<PlayedHit> Graces { get; } = [];
        public PlayedHit? Main { get; set; }
        public int Strokes { get; set; } // buzz: the main hit and the strokes after it
        public bool Reported { get; set; }
    }
}
