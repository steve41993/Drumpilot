using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Midi;
using Drumpilot.Notation;

namespace Drumpilot.App.ViewModels;

/// <summary>A wrong hit to draw on the page: its song position and the pad (null = not in the mapping).</summary>
public sealed record WrongHit(double Tick, DrumInstrument? Instrument);

/// <summary>
/// A hit as played (#162): where in the song (tick, back in the loop's bars), the pad, how hard (MIDI velocity 0–127) and its rating
/// (Perfect, Early, Late or Wrong; a grace note or buzz stroke counts as Perfect), and when it was judged (<see cref="Stopwatch"/>
/// timestamp; the bar falls back from then, #204). The strength bars of the play view show them.
/// </summary>
public sealed record PlayedStroke(double Tick, DrumInstrument? Instrument, int Velocity, Rating Rating, double OffsetMs, long At = 0);

/// <summary>
/// A hit while nothing is judged (#205: the play view open but stopped, paused or counting in): its pad (null = not in the mapping),
/// how hard, and when (<see cref="Stopwatch"/> timestamp). Its strength bar shows on the current row, so the pads can be checked before
/// playing.
/// </summary>
public sealed record FreeHit(DrumInstrument? Instrument, int Velocity, long At);

/// <summary>Where a judgement was in the song (#57): the tick and the written bar (0-based); null when unknown.</summary>
public sealed record SongPlace(double? Tick, int? Bar);

/// <summary>
/// A loop of the play view (#41): the ticks from <paramref name="FromTick"/> to <paramref name="UntilTick"/>. <paramref name="Seamless"/>: the
/// transport plays it again and again and song time jumps back at its end; otherwise each round is a run of its own.
/// </summary>
/// <param name="Rounds">Limits a seamless loop to so many rounds (a Perform run of a technique, #56 feedback); null = until stopped.</param>
public sealed record LoopRange(long FromTick, long UntilTick, bool Seamless, int? Rounds = null);

/// <summary>
/// Live feedback in the play view (#29, mockup 01): judges the kit's hits while the song plays, keeps the judgement of every
/// note for the coloured noteheads and their tooltips, and the counters (Missed / Early / Perfect / Late / Wrong, accuracy, mean
/// offset, Perfect streak) until Reset. Hits are timed on the driver thread from the audio clock and judged on the UI thread.
/// </summary>
public sealed partial class LiveFeedbackViewModel : ObservableObject
{
    /// <summary>A note is only called missed this long after its window passed, so a hit still on its way can take it.</summary>
    public const double DecisionDelayMs = 30;

    /// <summary>Below this mean offset the player is on time (neither rushing nor dragging).</summary>
    public const double OnTimeMs = 2;

    private static readonly CompositeFormat AccuracyFormat = CompositeFormat.Parse(Strings.PlayAccuracy);
    private static readonly CompositeFormat StreakFormat = CompositeFormat.Parse(Strings.PlayStreak);
    private static readonly CompositeFormat PositionFormat = CompositeFormat.Parse(Strings.PlayTipPosition);
    private static readonly CompositeFormat VelocityFormat = CompositeFormat.Parse(Strings.PlayVelocity);
    private static readonly CompositeFormat VelocityAsFormat = CompositeFormat.Parse(Strings.PlayVelocityAs);
    private static readonly CompositeFormat VelocityNotatedFormat = CompositeFormat.Parse(Strings.PlayVelocityNotated);
    private static readonly CompositeFormat OrnamentGraceOkFormat = CompositeFormat.Parse(Strings.OrnamentGraceOk);
    private static readonly CompositeFormat OrnamentGraceMissingFormat = CompositeFormat.Parse(Strings.OrnamentGraceMissing);
    private static readonly CompositeFormat OrnamentGraceSpacingFormat = CompositeFormat.Parse(Strings.OrnamentGraceSpacing);
    private static readonly CompositeFormat OrnamentBuzzOkFormat = CompositeFormat.Parse(Strings.OrnamentBuzzOk);
    private static readonly CompositeFormat OrnamentBuzzFormat = CompositeFormat.Parse(Strings.OrnamentBuzzStrokes);
    private static readonly string[] Syllables = Strings.PlayCountSyllables.Split('|'); // e + a trip let

    private readonly AudioService? _audio;
    private readonly MidiService? _midi;
    private readonly Dictionary<NoteRef, Judgement> _notes = [];
    // #225: what the page draws, kept with _notes as each judgement comes (the view used to copy all of them at every hit).
    private readonly Dictionary<NoteRef, int> _heads = [];
    private readonly Dictionary<NoteRef, bool> _offTime = [];
    private readonly List<WrongHit> _wrongHits = [];
    private readonly List<PlayedStroke> _strokes = [];

    /// <summary>The play view shows the hits of one row; older ones are dropped.</summary>
    private const int KeptStrokes = 256;
    private readonly Dictionary<NoteRef, OrnamentOutcome> _ornaments = []; // the last outcome of each ornament note (#50)
    private JudgingTally _tally = new();
    private JudgingTally _runTally = new();
    private readonly List<Judgement> _runJudgements = [];
    private readonly List<SongPlace> _runPlaces = [];
    private JudgingEngine? _engine;
    private Song? _song;
    private TempoMap? _tempoMap;
    private double _startMs;
    private volatile bool _active;
    private Timeline? _timeline;
    private WaitJudge? _wait;
    private LoopRange? _loop;
    private double _loopStartMs;
    private double _loopMs;
    private int _roundNotes; // notes in one round of the loop
    private int _round; // the round the seamless loop is in
    private int _firstFullRound; // 1 when judging started inside the loop: that first round is not complete
    private int _lastReported = -1;
    private double _lastNowMs; // song time as the transport reports it (it jumps back at the loop end)
    private double _nowMs; // the same, counted on over the rounds
    private readonly Dictionary<int, (JudgingTally Tally, int Decided)> _rounds = [];
    private readonly List<JudgingTally> _completed = [];

    public LiveFeedbackViewModel(AudioService? audio = null, MidiService? midi = null, Action<Action>? post = null)
    {
        _audio = audio;
        _midi = midi;
        if (audio is null || midi is null || post is null)
            return;
        midi.KitEventReceived += e =>
        {
            // On the driver thread: read the audio clock right away, then judge on the UI thread. Wait mode needs no clock.
            if (_wait is not null && e.Kind == KitEventKind.Hit)
                post(() => WaitHit(e.Played, e.Velocity, e.Note, e.HiHatThreeLevels));
            else if (_active && e.Kind == KitEventKind.Hit && audio.HitMs(e.Timestamp, midi.InputLatencyMs, midi.Latency.FineTuneMs) is { } ms)
                post(() => Hit(ms, e.Played, e.Velocity, e.Note, e.HiHatThreeLevels));
            else if (e.Kind == KitEventKind.Hit)
                post(() => FreeHit(e.Played, e.Velocity)); // #205: nothing to judge, the strength bar still shows
        };
    }

    /// <summary>The timing windows; Normal and lenient until the difficulty presets (#31) and strictness (M6).</summary>
    public JudgingSettings Settings { get; set; } = JudgingSettings.Normal;

    [ObservableProperty]
    private int _missed;

    [ObservableProperty]
    private int _early;

    [ObservableProperty]
    private int _perfect;

    [ObservableProperty]
    private int _late;

    [ObservableProperty]
    private int _wrong;

    [ObservableProperty]
    private string _accuracyText = "";

    [ObservableProperty]
    private string _offsetText = "";

    [ObservableProperty]
    private string _streakText = "";

    /// <summary>The velocity indicator (#49): the last hit's velocity and the dynamic it makes against the normal hits around it,
    /// "Velocity 104 · accent ✓" or "Velocity 90 · normal, notated accent".</summary>
    [ObservableProperty]
    private string _velocityText = "";

    /// <summary>The last hit's velocity, 0–1 (the bar of the indicator).</summary>
    [ObservableProperty]
    private double _velocityLevel;

    /// <summary>The last hit did not have the notated dynamic (the indicator turns orange).</summary>
    [ObservableProperty]
    private bool _velocityOff;

    [ObservableProperty]
    private int _streak;

    /// <summary>False when no kit is connected (the counter bar says where to choose one).</summary>
    [ObservableProperty]
    private bool _hasKit = true;

    /// <summary>Changes whenever the page must redraw the coloured heads or wrong hits.</summary>
    public int Version { get; private set; }

    /// <summary>The latest judgement of each drawn note (a repeat played again overwrites it).</summary>
    public IReadOnlyDictionary<NoteRef, Judgement> Notes => _notes;

    public IReadOnlyList<WrongHit> WrongHits => _wrongHits;

    /// <summary>
    /// #225: the rating of each judged note as the notation's layer index (<see cref="Notes"/>' ratings), kept up to date: the page
    /// draws from this dictionary itself, without copying it at every hit.
    /// </summary>
    public IReadOnlyDictionary<NoteRef, int> HeadRatings => _heads;

    /// <summary>#213, #225: the judged notes missed by a hit too far off (true = too early), kept up to date like <see cref="HeadRatings"/>.</summary>
    public IReadOnlyDictionary<NoteRef, bool> OffTimeNotes => _offTime;

    /// <summary>
    /// #225: changes when wrong hits are taken away (a new run, a loop round, Reset); while it stays, <see cref="WrongHits"/> only grows,
    /// so the page only places the new ones.
    /// </summary>
    public int WrongHitsCleared { get; private set; }

    private void SetNote(NoteRef key, Judgement judgement)
    {
        _notes[key] = judgement;
        _heads[key] = (int)judgement.Rating;
        if (OffTimeHeads.IsOffTime(judgement) is { } early)
            _offTime[key] = early;
        else
            _offTime.Remove(key);
    }

    private void RemoveNotes(Func<Judgement, bool> which)
    {
        foreach (var key in _notes.Where(n => which(n.Value)).Select(n => n.Key).ToList())
        {
            _notes.Remove(key);
            _heads.Remove(key);
            _offTime.Remove(key);
            _ornaments.Remove(key);
        }
    }

    private void RemoveWrongHits(Predicate<WrongHit> which)
    {
        if (_wrongHits.RemoveAll(which) > 0)
            WrongHitsCleared++;
    }

    /// <summary>The latest hits as played, oldest first (#162: the strength bars).</summary>
    public IReadOnlyList<PlayedStroke> Strokes => _strokes;

    private readonly List<FreeHit> _freeHits = [];
    private const int KeptFreeHits = 32;

    /// <summary>The latest hits while nothing was judged (#205), oldest first: their strength bars show on the current row.</summary>
    public IReadOnlyList<FreeHit> FreeHits => _freeHits;

    /// <summary>Counts the free hits, so the view knows when to draw (#205).</summary>
    public int FreeVersion { get; private set; }

    /// <summary>A hit while nothing is judged (#205): stopped, paused, or in the count-in.</summary>
    internal void FreeHit(MappedPad? pad, int velocity)
    {
        _freeHits.Add(new FreeHit(pad?.Instrument, velocity, Stopwatch.GetTimestamp()));
        if (_freeHits.Count > KeptFreeHits)
            _freeHits.RemoveRange(0, _freeHits.Count - KeptFreeHits);
        FreeVersion++;
    }

    public bool IsActive => _active;

    /// <summary>The judgements since <see cref="BeginRun"/> (one play → stop, for the run summary #30).</summary>
    public JudgingTally RunTally => _runTally;

    /// <summary>A new run starts: its own tally (the counters keep running until Reset).</summary>
    public void BeginRun()
    {
        _runTally = new JudgingTally();
        _runJudgements.Clear();
        _runPlaces.Clear();
    }

    /// <summary>
    /// A paused run goes on (#152) from the start of the bar it paused in: what was played of that bar (the last judgements from
    /// <paramref name="fromTick"/> on) leaves the run, because it is played again.
    /// </summary>
    public void ResumeRun(long fromTick)
    {
        var keep = _runPlaces.Count;
        while (keep > 0 && _runPlaces[keep - 1].Tick is { } tick && tick >= fromTick)
            keep--;
        if (keep == _runPlaces.Count)
            return;
        _runJudgements.RemoveRange(keep, _runJudgements.Count - keep);
        _runPlaces.RemoveRange(keep, _runPlaces.Count - keep);
        _runTally = new JudgingTally();
        foreach (var j in _runJudgements)
            _runTally.Add(j);
    }

    /// <summary>The judgements of the run in order (they also count for "today on this item").</summary>
    public IReadOnlyList<Judgement> RunJudgements => _runJudgements;

    /// <summary>Where each of <see cref="RunJudgements"/> was in the song (#57): the note's tick and written bar, or the wrong hit's.</summary>
    public IReadOnlyList<SongPlace> RunPlaces => _runPlaces;

    /// <summary>Opens the saved MIDI input if needed (the counter bar shows whether a kit is there).</summary>
    public async Task ConnectAsync()
    {
        if (_midi is not null)
            HasKit = await _midi.EnsureOpenAsync();
    }

    /// <summary>
    /// Starts judging the notes from <paramref name="fromTick"/> on, timed with <paramref name="tempoMap"/> (the practice tempo).
    /// Earlier judgements on the page stay; those from there on are cleared, because they are played again. With a
    /// <paramref name="loop"/> (#41) only its bars are judged, round after round when it is seamless; each complete round is
    /// reported with <see cref="RoundCompleted"/>.
    /// <para><paramref name="resume"/>: the run goes on at a new tempo (#130): nothing is played again, so the notes already decided
    /// stay decided (a hit just before the change keeps its rating), and judging reaches back a hit window for those still open.</para>
    /// </summary>
    public void Start(Song song, Timeline timeline, TempoMap tempoMap, long fromTick, LoopRange? loop = null, bool resume = false)
    {
        var decided = resume ? DecidedInThisPass() : [];
        if (resume)
            fromTick = Math.Max(loop?.FromTick ?? 0, (long)tempoMap.ToTicks(Math.Max(0, tempoMap.ToSeconds(fromTick) - Settings.MissedBeyondMs / 1000)));
        bool Open(ExpectedNote n) => !decided.Contains((n.Tick, n.Instrument, n.Zone));
        _song = song;
        _timeline = timeline;
        _tempoMap = tempoMap;
        _loop = loop;
        _startMs = tempoMap.ToSeconds(fromTick) * 1000;
        if (!resume)
        {
            RemoveNotes(j => j.Note?.Source is { } s && s.Tick >= fromTick);
            RemoveWrongHits(w => w.Tick >= fromTick);
            _strokes.RemoveAll(w => w.Tick >= fromTick);
        }
        _rounds.Clear();
        _lastReported = -1;
        if (loop is null)
            _engine = new JudgingEngine(ExpectedNote.From(timeline, tempoMap, fromTick).Where(Open), Settings);
        else
        {
            _loopStartMs = tempoMap.ToSeconds(loop.FromTick) * 1000;
            _loopMs = tempoMap.ToSeconds(loop.UntilTick) * 1000 - _loopStartMs;
            _roundNotes = ExpectedNote.From(timeline, tempoMap, loop.FromTick, loop.UntilTick).Count;
            _round = 0;
            _lastNowMs = _nowMs = double.NegativeInfinity;
            _firstFullRound = fromTick > loop.FromTick || decided.Count > 0 ? 1 : 0;
            var first = ExpectedNote.From(timeline, tempoMap, Math.Max(fromTick, loop.FromTick), loop.UntilTick).Where(Open);
            _engine = new JudgingEngine(loop.Seamless && loop.Rounds is not <= 1 ? first.Concat(Round(1)) : first, Settings);
        }
        _active = true;
        Version++;
    }

    // The notes of the current pass (the round of a seamless loop that plays now) that the engine has decided, by position and pad.
    private HashSet<(long Tick, DrumInstrument Instrument, Zone Zone)> DecidedInThisPass()
    {
        if (_engine is not { } engine)
            return [];
        var round = _loop is { Seamless: true } && _roundNotes > 0 ? _round : -1;
        return engine.DecidedNotes.Where(n => round < 0 || n.Id / _roundNotes == round).Select(n => (n.Tick, n.Instrument, n.Zone)).ToHashSet();
    }

    /// <summary>Every judgement as it is made (the gap click sorts them into silent and clicked bars, #44).</summary>
    public event Action<Judgement>? Judged;

    /// <summary>A seamless loop went round: the round (0-based) that is heard now (a Perform run ends after its last one).</summary>
    public event Action<int>? RoundStarted;

    /// <summary>A round of the loop was judged completely (#41): its tally (every note decided, the wrong hits until then).</summary>
    public event Action<JudgingTally>? RoundCompleted;

    // Round k of a seamless loop: its notes counted on in time, with ids of their own.
    private IEnumerable<ExpectedNote> Round(int k) =>
        ExpectedNote.From(_timeline!, _tempoMap!, _loop!.FromTick, _loop.UntilTick, k * _roundNotes).Select(n => n with { TimeMs = n.TimeMs + k * _loopMs });

    // The transport's song time jumps back at the loop end; judging counts on over the rounds.
    private double Unwrapped(double nowMs)
    {
        if (_loop is not { Seamless: true } loop || _loopMs <= 0)
            return nowMs;
        if (nowMs < _lastNowMs - _loopMs / 2)
        {
            _round++;
            if (loop.Rounds is not { } rounds || _round + 1 < rounds)
                _engine?.Extend(Round(_round + 1), forgetBeforeMs: _nowMs - _loopMs); // the last round has no next one
            RemoveWrongHits(w => w.Tick >= loop.FromTick && w.Tick < loop.UntilTick); // the new round marks its own
            _strokes.RemoveAll(w => w.Tick >= loop.FromTick && w.Tick < loop.UntilTick);
            Version++;
            RoundStarted?.Invoke(_round);
        }
        _lastNowMs = nowMs;
        return _nowMs = nowMs + _round * _loopMs;
    }

    // Round k of a loop is complete when all its notes are decided; a round that judging started inside of is not reported.
    private void CountRound(Judgement j)
    {
        var round = j.Note is { } note ? (_roundNotes > 0 ? note.Id / _roundNotes : 0)
            : j.Hit is { } hit && _loopMs > 0 ? Math.Max(0, (int)Math.Floor((hit.TimeMs - _loopStartMs) / _loopMs)) : 0;
        if (round < _firstFullRound || round <= _lastReported || _roundNotes == 0)
            return;
        var (tally, decided) = _rounds.TryGetValue(round, out var r) ? r : (new JudgingTally(), 0);
        tally.Add(j);
        if (j.IsNoteRating)
            decided++;
        _rounds[round] = (tally, decided);
        if (decided < _roundNotes)
            return;
        _rounds.Remove(round);
        _lastReported = round;
        _completed.Add(tally);
    }

    // A time counted on over the rounds, back in the loop's bars (for drawing).
    private double InRound(double ms) =>
        _loop is { Seamless: true } && _loopMs > 0 && ms >= _loopStartMs + _loopMs ? ms - Math.Floor((ms - _loopStartMs) / _loopMs) * _loopMs : ms;

    /// <summary>
    /// Wait mode (#43): the notes from <paramref name="fromTick"/> to <paramref name="untilTick"/> (the song's end if null) are played
    /// chord by chord at the player's pace; only the pads count. Their colours from there on are cleared.
    /// </summary>
    public void StartWait(Song song, Timeline timeline, long fromTick, long? untilTick)
    {
        Stop();
        _song = song;
        _timeline = timeline;
        _tempoMap = timeline.TempoMap;
        _loop = null;
        RemoveNotes(j => j.Note?.Source is { } s && s.Tick >= fromTick && (untilTick is null || s.Tick < untilTick));
        RemoveWrongHits(w => w.Tick >= fromTick && (untilTick is null || w.Tick < untilTick));
        _strokes.RemoveAll(w => w.Tick >= fromTick && (untilTick is null || w.Tick < untilTick));
        _wait = new WaitJudge(ExpectedNote.From(timeline, timeline.TempoMap, fromTick, untilTick), Settings.Strictness);
        _active = true;
        Version++;
    }

    /// <summary>The wait mode run (null otherwise): the chord the cursor waits at.</summary>
    public WaitJudge? Wait => _wait;

    /// <summary>Wait mode: the chord was played and the next one waits (or all are done: <see cref="WaitJudge.IsComplete"/>).</summary>
    public event Action? WaitAdvanced;

    /// <summary>A hit in wait mode: right for an open note of the chord waited for, else wrong (drawn at the chord).</summary>
    internal void WaitHit(MappedPad? pad, int velocity = 100, int? midiNote = null, bool hiHatThreeLevels = false)
    {
        if (_wait is not { } wait)
            return;
        var chord = wait.Current;
        var at = chord?[0].TimeMs ?? 0;
        var judgement = wait.Hit(new PlayedHit(at, pad?.Instrument, pad?.Zone ?? Zone.Default, velocity, pad?.Articulation ?? Articulation.None)
            { MidiNote = midiNote, HiHatThreeLevels = hiHatThreeLevels });
        Add([judgement]);
        if (!ReferenceEquals(chord, wait.Current))
            WaitAdvanced?.Invoke();
    }

    /// <summary>A round of a loop with a count-in before every round ends (#41): its notes not hit by now are missed.</summary>
    public void FinishRound()
    {
        if (_engine is not null)
            Add(_engine.Finish());
    }

    /// <summary>Stops judging; notes not decided yet stay open (the player stopped before them).</summary>
    public void Stop()
    {
        _active = false;
        _engine = null;
        _wait = null;
    }

    /// <summary>Called every frame while playing: notes whose window has passed are missed.</summary>
    public void Update()
    {
        if (_active && _audio is not null && _midi is not null
            && _audio.HitMs(Stopwatch.GetTimestamp(), _midi.InputLatencyMs, _midi.Latency.FineTuneMs) is { } now)
            Advance(now - DecisionDelayMs);
    }

    internal void Advance(double nowMs)
    {
        if (_engine is not null)
            Add(_engine.Advance(Unwrapped(nowMs)));
    }

    /// <summary>A hit at song time <paramref name="timeMs"/> (after latency compensation).</summary>
    internal void Hit(double timeMs, MappedPad? pad, int velocity = 100, int? midiNote = null, bool hiHatThreeLevels = false)
    {
        // A hit in a seamless loop belongs to the round of the moment (it arrives within milliseconds).
        if (_loop is { Seamless: true } && _loopMs > 0 && _nowMs > double.NegativeInfinity)
            timeMs += Math.Round((_nowMs + DecisionDelayMs - timeMs) / _loopMs) * _loopMs;
        // Hits during the count-in are not part of the run; their strength bars show anyway (#205).
        if (_engine is null || timeMs < _startMs - Settings.MissedBeyondMs)
        {
            FreeHit(pad, velocity);
            return;
        }
        var hit = new PlayedHit(timeMs, pad?.Instrument, pad?.Zone ?? Zone.Default, velocity, pad?.Articulation ?? Articulation.None)
            { MidiNote = midiNote, HiHatThreeLevels = hiHatThreeLevels };
        Add([_engine.Hit(hit)]);
    }

    /// <summary>Runs before the score is reset (#227): the play view shows a summary that still waits for quiet first.</summary>
    public Action? BeforeReset { get; set; }

    [RelayCommand]
    private void Reset()
    {
        BeforeReset?.Invoke();
        _tally = new JudgingTally();
        _notes.Clear();
        _heads.Clear();
        _offTime.Clear();
        _ornaments.Clear();
        _wrongHits.Clear();
        WrongHitsCleared++;
        _strokes.Clear();
        Streak = 0;
        Version++;
        UpdateCounters();
    }

    private void Add(IReadOnlyList<Judgement> judgements)
    {
        if (judgements.Count == 0)
            return;
        foreach (var j in judgements)
        {
            _tally.Add(j);
            _runTally.Add(j);
            _runJudgements.Add(j);
            _runPlaces.Add(PlaceOf(j));
            if (j is { IsHit: true, Hit: { } played })
                ShowVelocity(j, played.Velocity);
            // Every hit as played (#162): rated, wrong, or a grace note / buzz stroke of its ornament; a note hit too late is a miss
            // with its hit, shown as late.
            if (j.Hit is { } stroke && _tempoMap is not null)
                AddStroke(new PlayedStroke(_tempoMap.ToTicks(InRound(stroke.TimeMs) / 1000), stroke.Instrument, stroke.Velocity, j.Rating switch
                {
                    Rating.Stroke or Rating.Ornament => Rating.Perfect,
                    Rating.Missed => (j.OffsetMs ?? 0) < 0 ? Rating.Early : Rating.Late,
                    var r => r,
                }, j.OffsetMs ?? 0, Stopwatch.GetTimestamp()));
            if (j.Rating is not (Rating.Stroke or Rating.Ornament)) // grace notes and buzz strokes belong to their note (#50)
                Streak = j.Rating == Rating.Perfect ? Streak + 1 : 0;
            if (j is { Ornament: { } ornament, Note.Source: { } ornamented })
                _ornaments[new NoteRef(ornamented.Measure.WrittenIndex, ornamented.Note)] = ornament;
            else if (j.IsNoteRating && j.Note?.Source is { } source)
                SetNote(new NoteRef(source.Measure.WrittenIndex, source.Note), j);
            else if (j.Rating == Rating.Wrong && j.Hit is { } hit && _tempoMap is not null)
                _wrongHits.Add(new WrongHit(_tempoMap.ToTicks(InRound(hit.TimeMs) / 1000), hit.Instrument));
            if (_loop is not null)
                CountRound(j);
            Judged?.Invoke(j);
        }
        Version++;
        UpdateCounters();
        // After the batch: a handler may change the tempo, which starts judging again (the tempo trainer, #42).
        var completed = _completed.ToList();
        _completed.Clear();
        foreach (var round in completed)
            RoundCompleted?.Invoke(round);
    }

    private void AddStroke(PlayedStroke stroke)
    {
        _strokes.Add(stroke);
        if (_strokes.Count > KeptStrokes)
            _strokes.RemoveRange(0, _strokes.Count - KeptStrokes);
    }

    // A note: its tick and written bar; a wrong hit: the tick it was played at and the bar there (#57).
    private SongPlace PlaceOf(Judgement j)
    {
        if (j.Note?.Source is { } source)
            return new SongPlace(source.Tick, source.Measure.WrittenIndex);
        if (j.Hit is not { } hit || _tempoMap is null)
            return new SongPlace(null, null);
        var tick = _tempoMap.ToTicks(InRound(hit.TimeMs) / 1000);
        var bar = _timeline?.Measures.LastOrDefault(m => m.StartTick <= tick)?.WrittenIndex;
        return new SongPlace(tick, bar);
    }

    private void UpdateCounters()
    {
        Missed = _tally.Missed;
        Early = _tally.Early;
        Perfect = _tally.Perfect;
        Late = _tally.Late;
        Wrong = _tally.Wrong;
        var culture = CultureInfo.CurrentCulture;
        AccuracyText = _tally.Accuracy is { } accuracy ? string.Format(culture, AccuracyFormat, 100 * accuracy) : "";
        OffsetText = _tally.Offsets is { } offsets
            ? Ms(offsets.MeanMs) + ", " + (Math.Abs(offsets.MeanMs) < OnTimeMs ? Strings.PlayOnTime : offsets.MeanMs < 0 ? Strings.PlayRushing : Strings.PlayDragging)
            : "";
        StreakText = string.Format(culture, StreakFormat, Streak);
    }

    /// <summary>"+41 ms", "−7 ms" (a real minus sign, as in the mockups).</summary>
    public static string Ms(double ms) => Math.Round(ms).ToString("+0;−0;0", CultureInfo.CurrentCulture) + " ms";

    /// <summary>The tooltip of a judged note: "Late · +41 ms" and "Hi-hat · bar 1, beat 3 +"; null if not judged.</summary>
    public string? TipFor(NoteRef note)
    {
        if (!_notes.TryGetValue(note, out var j))
            return null;
        var rating = j.Rating switch
        {
            Rating.Perfect => Strings.PlayPerfect,
            Rating.Early => Strings.PlayEarly,
            Rating.Late => Strings.PlayLate,
            Rating.Missed => Strings.PlayMissed,
            _ => Strings.PlayWrong,
        };
        var first = j.OffsetMs is { } offset ? rating + " · " + Ms(offset) : rating;
        var tip = first + "\n" + NoteText.Instrument(note.Note.Instrument) + " · " + Position(note);
        if (j is { IsHit: true, Hit: { } played })
            tip += "\n" + VelocityLine(Dynamics.JudgeOne(j, _runJudgements), played.Velocity); // #49
        if (_ornaments.TryGetValue(note, out var ornament))
            tip += "\n" + OrnamentLine(ornament); // #50
        // #48, #77: the hi-hat counted under lenient judging, but in another pedal position than notated.
        return j is { Reason: JudgementReason.HiHatOpenClosed, Hit: { } hit }
            ? tip + "\n" + string.Format(CultureInfo.CurrentCulture, HiHatLevelsFormat, HiHatState(hit.Articulation), HiHatState(note.Note.Articulation))
            : tip;
    }

    private static readonly CompositeFormat HiHatLevelsFormat = CompositeFormat.Parse(Strings.PlayTipHiHatLevels);

    // "open", "half-open" or "closed" (#77)
    private static string HiHatState(Articulation articulation) => JudgingEngine.HiHatLevel(articulation) switch
    {
        2 => Strings.HiHatStateOpen,
        1 => Strings.HiHatStateHalfOpen,
        _ => Strings.HiHatStateClosed,
    };

    /// <summary>The outcome of the ornament of a judged note (#50), if it has one.</summary>
    public OrnamentOutcome? OrnamentOf(NoteRef note) => _ornaments.GetValueOrDefault(note);

    /// <summary>"Flam ✓ · grace note 34 ms before", "Drag: 1 of 2 grace notes", "Buzz ✓ · 6 strokes (6 needed)".</summary>
    public static string OrnamentLine(OrnamentOutcome o)
    {
        var culture = CultureInfo.CurrentCulture;
        var name = OrnamentName(o.Kind);
        if (o.Kind == OrnamentKind.Buzz)
            return string.Format(culture, o.IsCorrect ? OrnamentBuzzOkFormat : OrnamentBuzzFormat, name, o.Strokes, o.Needed);
        if (o.IsCorrect)
            return string.Format(culture, OrnamentGraceOkFormat, name, Math.Round(o.SpacingMs ?? 0));
        return o.Strokes < o.Needed
            ? string.Format(culture, OrnamentGraceMissingFormat, name, o.Strokes, o.Needed)
            : string.Format(culture, OrnamentGraceSpacingFormat, name, Math.Round(o.SpacingMs ?? 0),
                o.Kind == OrnamentKind.Flam ? OrnamentRules.FlamMaxMs : OrnamentRules.DragMaxMs);
    }

    public static string OrnamentName(OrnamentKind kind) => kind switch
    {
        OrnamentKind.Flam => Strings.OrnamentFlam,
        OrnamentKind.Drag => Strings.OrnamentDrag,
        _ => Strings.OrnamentBuzz,
    };

    // The velocity indicator for the last hit (#49), against the normal hits of this run so far.
    private void ShowVelocity(Judgement judgement, int velocity)
    {
        var dynamics = Dynamics.JudgeOne(judgement, _runJudgements);
        VelocityText = VelocityLine(dynamics, velocity);
        VelocityLevel = Math.Clamp(velocity / 127.0, 0, 1);
        VelocityOff = dynamics is { IsCorrect: false };
    }

    /// <summary>"Velocity 104 · accent ✓", "Velocity 90 · normal, notated accent", or just "Velocity 90" without a reference.</summary>
    public static string VelocityLine(DynamicsJudgement? dynamics, int velocity)
    {
        var culture = CultureInfo.CurrentCulture;
        return dynamics is null ? string.Format(culture, VelocityFormat, velocity)
            : dynamics.IsCorrect ? string.Format(culture, VelocityAsFormat, velocity, DynamicName(dynamics.Played))
            : string.Format(culture, VelocityNotatedFormat, velocity, DynamicName(dynamics.Played), DynamicName(dynamics.Notated));
    }

    private static string DynamicName(Dynamic dynamic) => dynamic switch
    {
        Dynamic.Accent => Strings.DynamicAccent,
        Dynamic.Ghost => Strings.DynamicGhost,
        _ => Strings.DynamicNormal,
    };

    // "bar 1, beat 3 +": the written bar and the beat, with the counting syllable of 8ths, 16ths and triplets.
    private string Position(NoteRef note)
    {
        var signature = _song is { } song && note.MeasureIndex < song.Measures.Count ? song.Measures[note.MeasureIndex].TimeSignature : TimeSignature.FourFour;
        var beat = note.Note.Offset / signature.TicksPerBeat;
        var rest = note.Note.Offset % signature.TicksPerBeat;
        var syllable = (rest * 12 / signature.TicksPerBeat, rest * 12 % signature.TicksPerBeat) switch
        {
            (3, 0) => Syllables[0],
            (6, 0) => Syllables[1],
            (9, 0) => Syllables[2],
            (4, 0) => Syllables[3],
            (8, 0) => Syllables[4],
            _ => "",
        };
        var text = string.Format(CultureInfo.CurrentCulture, PositionFormat, note.MeasureIndex + 1, beat + 1);
        return syllable.Length > 0 ? text + " " + syllable : text;
    }
}
