namespace Drumpilot.Midi;

/// <summary>
/// One step of the learn wizard: a pad to hit, (null) the hi-hat pedal to move, or (#77) the hi-hat played with the pedal in a
/// <see cref="Position"/> (closed, half-open) to learn where the player keeps it.
/// </summary>
public sealed record LearnStep(MappedPad? Pad, HiHatPedalState? Position = null)
{
    public bool IsPedal => Pad is null && Position is null;

    /// <summary>The hi-hat is hit with the pedal held in <see cref="Position"/> (#77).</summary>
    public bool IsPosition => Pad is null && Position is not null;

    public bool IsHalfOpen => Pad is null && Position == HiHatPedalState.HalfOpen;

    /// <summary>
    /// "Calibrate pedal": the pedal's range, then the hi-hat played closed and half-open as the player plays them (#77). Played closed
    /// is often short of the pedal's end (the owner's kit: 95–102 of 126), so the closed threshold comes from the hits, not the range.
    /// </summary>
    public static IReadOnlyList<LearnStep> PedalCalibration { get; } =
        [new(Pad: null), new(Pad: null, HiHatPedalState.Closed), new(Pad: null, HiHatPedalState.HalfOpen)];
}

public enum LearnResultKind
{
    /// <summary>Nothing for this step (note-off, clock, another controller, …).</summary>
    Ignored,

    /// <summary>A hit on the current pad; the step collects hits (all zones, soft and hard) until <see cref="MappingLearner.Next"/>.</summary>
    Heard,

    /// <summary>The pad is learned (Next after hits); <see cref="LearnResult.Learned"/> holds its notes and velocity range. The wizard moved on.</summary>
    PadLearned,

    /// <summary>The pedal moved; the range so far is in <see cref="MappingLearner.PedalRange"/>.</summary>
    PedalMoved,
}

/// <param name="SharedWith">A pad learned earlier in this session that sends the same note (e.g. an open hi-hat whose module sends
/// the closed note and lets the pedal decide); the note stays there.</param>
/// <param name="RangeKept">The soft and hard hit were too close to give a velocity range; the pad keeps 1–127.</param>
public sealed record LearnResult(LearnResultKind Kind, PadMapping? Learned = null, MappedPad? SharedWith = null, bool RangeKept = false)
{
    public static LearnResult Ignored { get; } = new(LearnResultKind.Ignored);
}

/// <summary>
/// The learn wizard's session (#26, #118): steps through the rows ("hit every zone of the pad you want counted here, softly and hard,
/// then Next") and the hi-hat pedal ("move it fully open and closed"). Hi-hat notes heard only while the pedal was open become the
/// row's open notes (the fallback without pedal data); without pedal data the General MIDI open notes 46 and 26 are. Reads MIDI messages on the UI thread and reports what was learned; the caller applies it to
/// the profile (<see cref="MappingProfile.WithPad"/>), so notes another pad had move to the learned one. A note learned for one pad
/// in this session is not taken by a later pad.
/// </summary>
/// <param name="isHiHatNote">Which notes are the hi-hat (the profile's), so the closed and half-open steps count only hi-hat hits (#77);
/// null counts every note.</param>
public sealed class MappingLearner(IReadOnlyList<LearnStep> steps, int hiHatController = 4, int hiHatOpenBelow = 70, Func<int, bool>? isHiHatNote = null)
{
    /// <summary>Notes that mean an open hi-hat in General MIDI and on many modules (bow, edge).</summary>
    private static readonly int[] GeneralMidiOpenNotes = [46, 26];

    /// <summary>Soft and hard hit must be at least this far apart to set a velocity range.</summary>
    public const int MinimumVelocitySpread = 30;

    /// <summary>The pedal must have moved over at least this range before it can be finished.</summary>
    public const int MinimumPedalRange = 40;

    /// <summary>Hi-hat hits the half-open step needs before it can be finished (#77).</summary>
    public const int MinimumHalfOpenHits = 3;

    /// <summary>Half-open must be at least this far from fully open and from closed to get a band of its own (#77).</summary>
    public const int MinimumHalfOpenMargin = 10;

    private static readonly int[] IgnoredControllers = [120, 121, 123]; // sound off, reset, all notes off

    private readonly Dictionary<int, MappedPad> _learned = [];
    private readonly List<(int Note, int Velocity, bool? Open)> _hits = [];
    private int _hiHatController = hiHatController;
    private int _hiHatOpenBelow = hiHatOpenBelow;
    private int? _pedal;
    private readonly Dictionary<int, (int Min, int Max)> _controllers = [];
    private (int Open, int Closed)? _pedalSpan;
    private int? _playedClosed;
    private readonly List<int> _positionValues = [];

    public IReadOnlyList<LearnStep> Steps { get; } = steps;

    public int Index { get; private set; }

    public LearnStep? Current => Index < Steps.Count ? Steps[Index] : null;

    public bool IsFinished => Current is null;

    /// <summary>Hits on the current pad so far.</summary>
    public int HitCount => _hits.Count;

    /// <summary>The notes heard on the current pad so far, e.g. bow and edge.</summary>
    public IReadOnlyList<int> HeardNotes => _hits.Select(h => h.Note).Distinct().ToList();

    /// <summary>The controller that moved most in the pedal step and its range, or null.</summary>
    public (int Controller, int Min, int Max)? PedalRange => _controllers.Count == 0 ? null
        : _controllers.Select(c => (Controller: c.Key, c.Value.Min, c.Value.Max)).MaxBy(c => c.Max - c.Min);

    public bool CanFinishPedal => Current is { IsPedal: true } && PedalRange is { } r && r.Max - r.Min >= MinimumPedalRange;

    /// <summary>The pedal values at the hi-hat hits of the current position step (#77).</summary>
    public IReadOnlyList<int> PositionValues => _positionValues;

    public bool CanFinishPosition => Current is { IsPosition: true } && _positionValues.Count >= MinimumHalfOpenHits;

    /// <summary>All pads of the mapping table, with the pedal step after the hi-hat foot (mockup 08's "Learn all pads").</summary>
    public static IReadOnlyList<LearnStep> AllPads()
    {
        var steps = MappingProfile.StandardPads.Select(p => new LearnStep(p)).ToList();
        var foot = steps.FindIndex(s => s.Pad!.Instrument == Core.Music.DrumInstrument.HiHatPedal);
        steps.Insert(foot + 1, new LearnStep(null));
        return steps;
    }

    public LearnResult Read(MidiMessage message)
    {
        if (message.Kind == MidiMessageKind.ControlChange && message.Note == _hiHatController)
            _pedal = message.Value; // where the pedal is while the hi-hat is hit
        switch (Current)
        {
            case { IsPedal: true } when message.Kind == MidiMessageKind.ControlChange && !IgnoredControllers.Contains(message.Note):
                var range = _controllers.TryGetValue(message.Note, out var r) ? r : (message.Value, message.Value);
                _controllers[message.Note] = (Math.Min(range.Item1, message.Value), Math.Max(range.Item2, message.Value));
                return new LearnResult(LearnResultKind.PedalMoved);
            case { IsPosition: true } when message.Kind == MidiMessageKind.NoteOn && message.Value > 0 && _pedal is { } position
                                            && (isHiHatNote?.Invoke(message.Note) ?? true):
                _positionValues.Add(position);
                return new LearnResult(LearnResultKind.Heard);
            case { Pad: { } pad } when message.Kind == MidiMessageKind.NoteOn:
                _hits.Add((message.Note, message.Value, _pedal is { } p ? p < _hiHatOpenBelow : null));
                return new LearnResult(LearnResultKind.Heard);
            default:
                return LearnResult.Ignored;
        }
    }

    private LearnResult CompletePad(MappedPad pad)
    {
        var notes = _hits.Select(h => h.Note).Distinct().ToList();
        var shared = notes.Where(n => _learned.TryGetValue(n, out var other) && other != pad).ToList();
        var own = notes.Except(shared).ToList();
        var soft = _hits.Min(h => h.Velocity);
        var hard = _hits.Max(h => h.Velocity);
        var rangeKept = hard - soft < MinimumVelocitySpread;
        var open = pad.Instrument == Core.Music.DrumInstrument.HiHat ? OpenNotes(own) : null;
        var learned = rangeKept ? new PadMapping(pad, own, OpenNotes: open) : new PadMapping(pad, own, soft, hard, open);
        foreach (var note in own)
            _learned[note] = pad;
        var sharedWith = shared.Count > 0 ? _learned[shared[0]] : null;
        Advance();
        return new LearnResult(LearnResultKind.PadLearned, learned, sharedWith, rangeKept);
    }

    /// <summary>Ends the pedal step: the controller that moved most, threshold in the middle of its range.</summary>
    public (int Controller, int OpenBelow) FinishPedal()
    {
        if (!CanFinishPedal)
            throw new InvalidOperationException("The pedal has not moved far enough.");
        var (controller, min, max) = PedalRange!.Value;
        (_hiHatController, _hiHatOpenBelow) = (controller, (min + max + 1) / 2);
        _pedalSpan = (min, max);
        Advance();
        return (_hiHatController, _hiHatOpenBelow);
    }

    /// <summary>The pedal where the player played closed (the closed step, #77), or null before it.</summary>
    public int? PlayedClosed => _playedClosed;

    /// <summary>Ends the closed step (#77): remembers where the player keeps the pedal closed (the median of the hits).</summary>
    public int FinishClosed()
    {
        if (Current is not { Position: HiHatPedalState.Closed } || !CanFinishPosition)
            throw new InvalidOperationException("Not enough closed hits.");
        _playedClosed = Median(_positionValues);
        Advance();
        return _playedClosed.Value;
    }

    /// <summary>
    /// Ends the half-open step (#77): the thresholds lie half way between fully open (the pedal step's range, else 0) and the half-open
    /// position, and between that and closed as played (else the range's end, else 127). Null for the closed threshold when half-open
    /// was too close to either: then there is no half-open band and the open threshold stays.
    /// </summary>
    public (int OpenBelow, int? ClosedFrom) FinishHalfOpen()
    {
        if (Current is not { IsHalfOpen: true } || !CanFinishPosition)
            throw new InvalidOperationException("Not enough half-open hits.");
        var open = _pedalSpan?.Open ?? 0;
        var closed = _playedClosed ?? _pedalSpan?.Closed ?? 127;
        var half = Median(_positionValues);
        Advance();
        if (half - open < MinimumHalfOpenMargin || closed - half < MinimumHalfOpenMargin)
            return (_hiHatOpenBelow, null);
        _hiHatOpenBelow = (open + half + 1) / 2;
        return (_hiHatOpenBelow, (half + closed + 1) / 2);
    }

    private static int Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    /// <summary>Ends the current pad step: learns what was hit, or (nothing hit) leaves the pad as it is.</summary>
    public LearnResult Next()
    {
        if (Current is { Pad: { } pad } && _hits.Count > 0)
            return CompletePad(pad);
        Advance();
        return LearnResult.Ignored;
    }

    /// <summary>Leaves the current step as it is.</summary>
    public void Skip() => Advance();

    // Open notes: heard only while the pedal was open; notes heard without pedal data count as open if General MIDI says so.
    private List<int>? OpenNotes(IReadOnlyList<int> notes)
    {
        var open = notes.Where(n => _hits.Where(h => h.Note == n).All(h => h.Open ?? GeneralMidiOpenNotes.Contains(n))).ToList();
        return open.Count > 0 ? open : null;
    }

    private void Advance()
    {
        Index++;
        _hits.Clear();
        _controllers.Clear();
        _positionValues.Clear();
    }
}
