using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;
using Drumpilot.Data;
using Drumpilot.Notation;

namespace Drumpilot.App.ViewModels;

/// <summary>Visual metronome state of the current moment (#20 refinement).</summary>
public enum BeatPulse
{
    None,
    Beat,
    Accent,
}

/// <summary>
/// The library item a song was opened from: its id (for the Perform grade, #40), the BPM goal of a technique, its pass rule and its own
/// strictness (#52; null = the practice type's).
/// </summary>
public sealed record PlayItem(int Id, double? BpmGoal, PassRule? PassRule = null, Strictness? Strictness = null, double? BestCleanBpm = null)
{
    public static PlayItem From(LibraryEntry entry) => new(entry.Id, entry.BpmGoal, entry.PassRule, entry.Strictness, entry.BestCleanBpm);
}

/// <summary>A loop of the play view (#41): played bars <paramref name="FirstBar"/>–<paramref name="LastBar"/>; <paramref name="Section"/> names it when it is one.</summary>
public sealed record PlayLoop(int FirstBar, int LastBar, string? Section);

/// <summary>A part of the scroll mode's timeline (#45): a section (or the bars between sections, colour −1) and how many bars it has.</summary>
public sealed record TimelineSegment(string Label, int Bars, int Colour);

/// <summary>An entry of the loop menu: a section and its bars.</summary>
public sealed record LoopChoice(PlayLoop Loop, string Label);

/// <summary>
/// The play view in page mode (#22, mockup 01): the song on pages, a cursor on the audio clock, page flips, practice tempo,
/// metronome toggles with a beat light. Live feedback, Perform, scroll mode, loop and the other practice tools are in place but
/// disabled until their issues.
/// </summary>
public sealed partial class PlayPageViewModel : PageViewModel
{
    public const int MinBpm = 20;
    public const int MaxBpm = 300;

    private static readonly CompositeFormat PositionFormat = CompositeFormat.Parse(Strings.PlayPosition);
    private static readonly CompositeFormat CountInPositionFormat = CompositeFormat.Parse(Strings.PlayCountInPosition);
    private static readonly CompositeFormat PercentFormat = CompositeFormat.Parse(Strings.PlayTempoPercent);
    private static readonly CompositeFormat CountInFormat = CompositeFormat.Parse(Strings.PlayCountIn);
    private static readonly CompositeFormat LoopBarFormat = CompositeFormat.Parse(Strings.PlayLoopBar);
    private static readonly CompositeFormat LoopBarsFormat = CompositeFormat.Parse(Strings.PlayLoopBars);
    private static readonly CompositeFormat LoopRoundFormat = CompositeFormat.Parse(Strings.PlayLoopRound);
    private static readonly CompositeFormat GapPatternFormat = CompositeFormat.Parse(Strings.PlayGapPattern);
    private static readonly CompositeFormat GapRandomFormat = CompositeFormat.Parse(Strings.PlayGapRandom);
    private static readonly CompositeFormat GapStatusFormat = CompositeFormat.Parse(Strings.PlayGapStatus);
    private static readonly CompositeFormat GapLevelFormat = CompositeFormat.Parse(Strings.PlayGapLevel);
    private static readonly CompositeFormat SummaryGapFormat = CompositeFormat.Parse(Strings.SummaryGap);
    private static readonly CompositeFormat NextSectionFormat = CompositeFormat.Parse(Strings.PlayNextSection);
    private static readonly CompositeFormat NextSectionOneFormat = CompositeFormat.Parse(Strings.PlayNextSectionOne);
    private static readonly CompositeFormat PerformRoundFormat = CompositeFormat.Parse(Strings.PlayPerformRound);
    private static readonly CompositeFormat PercentGoalFormat = CompositeFormat.Parse(Strings.PlayTempoPercentGoal);
    private static readonly CompositeFormat TrainerFailedFormat = CompositeFormat.Parse(Strings.PlayTrainerFailed);
    private static readonly CompositeFormat WaitForFormat = CompositeFormat.Parse(Strings.PlayWaitFor);
    private static readonly CompositeFormat TrainerStepFormat = CompositeFormat.Parse(Strings.PlayTrainerStep);
    private static readonly CompositeFormat TrainerBurstFormat = CompositeFormat.Parse(Strings.PlayTrainerBurst);
    private static readonly CompositeFormat TrainerStatusFormat = CompositeFormat.Parse(Strings.PlayTrainerStatus);
    private static readonly CompositeFormat TrainerBurstRoundFormat = CompositeFormat.Parse(Strings.PlayTrainerBurstRound);
    private static readonly CompositeFormat TrainerTargetRoundFormat = CompositeFormat.Parse(Strings.PlayTrainerTargetRound);
    private static readonly CompositeFormat PassStatusFormat = CompositeFormat.Parse(Strings.PlayPassStatus);
    private static readonly CompositeFormat PassReachedFormat = CompositeFormat.Parse(Strings.PlayPassReached);
    private static readonly CompositeFormat PassTitleFormat = CompositeFormat.Parse(Strings.SummaryPassTitle);
    private static readonly CompositeFormat PassDetailFormat = CompositeFormat.Parse(Strings.SummaryPassDetail);
    private static readonly CompositeFormat PassProgressFormat = CompositeFormat.Parse(Strings.SummaryPassProgress);
    private static readonly CompositeFormat GoalFormat = CompositeFormat.Parse(Strings.PlayGoal);
    private static readonly CompositeFormat BestCleanFormat = CompositeFormat.Parse(Strings.PlayBestClean);

    private readonly Action _close;
    private long _startTick; // where Play starts (a bar start); also where the cursor rests while stopped
    private bool _stoppedByUser;
    private int _run;
    private long _runStartTick; // where the last run started (Retry plays it again)
    private bool _abandoned; // Home or leaving: the run ends without a summary
    private readonly Dictionary<(DateOnly Day, string Item), DayTally> _today = [];

    public PlayPageViewModel(CommandRegistry commands, AudioService audio, PlaybackSettingsViewModel playback, NotationPreferences notation,
        MidiService midi, DifficultyViewModel difficulty, Action close, Action openSettings, Action togglePopOut)
        : base(Strings.PlayTitle, CommandScope.Play)
    {
        Audio = audio;
        Feedback = new LiveFeedbackViewModel(audio, midi, a => Avalonia.Threading.Dispatcher.UIThread.Post(a));
        Feedback.BeforeReset = FlushSummary; // #227: "Reset score" while the summary waits for quiet
        Difficulty = difficulty;
        Feedback.Settings = difficulty.Settings;
        difficulty.Changed += () =>
        {
            Feedback.Settings = JudgingFor();
            OnPropertyChanged(nameof(IsStrict));
            OnPropertyChanged(nameof(IsLenient));
            if (Feedback.IsActive)
                StartJudging(JudgeFrom()); // the notes ahead with the new windows
        };
        Playback = playback;
        Mixer = new MixerViewModel(playback, audio);
        Notation = notation;
        _close = close;
        OpenSettingsCommand = new RelayCommand(openSettings);
        TogglePopOutCommand = new RelayCommand(togglePopOut);
        Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioService.IsPlaying))
                OnPropertyChanged(nameof(IsPlaying));
            if (e.PropertyName is nameof(AudioService.IsPreparing) or nameof(AudioService.BackingPreparing))
            {
                OnPropertyChanged(nameof(IsPreparing));
                OnPropertyChanged(nameof(ShowsPlay));
                OnPropertyChanged(nameof(ShowsStop));
                OnPropertyChanged(nameof(ShowsBackingPreparing));
            }
            if (e.PropertyName is nameof(AudioService.BackingProgress) or nameof(AudioService.BackingPreparing))
                OnPropertyChanged(nameof(BackingPreparingText));
        };
        Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.SelectedSubdivision))
                OnPropertyChanged(nameof(SubdivisionLabel));
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.SelectedCountIn))
                OnPropertyChanged(nameof(CountInLabel));
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.MetronomeEnabled))
                OnPropertyChanged(nameof(MetronomeOn));
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.Scoring))
                OnPropertyChanged(nameof(ShowsScore));
        };

        string Play(string id, string title, string[] gestures, Action action) =>
            commands.Register($"play.{id}", title, gestures, CommandScope.Play, action).TitleWithGesture;
        PlayTip = Play("toggle", Strings.CommandPlayStop, ["Space"], () =>
        {
            if (IsKeyRepeatAfterHold())
                return; // #151: the key repeats of a hold that stopped the run
            if (IsHolding)
                return; // key repeats while Space is held
            if (IsPreparing)
            {
                // #234: a second press cancels; the key repeats of the press that started it do not.
                var repeat = _spaceDown && Environment.TickCount64 - _spaceAt < FirstRepeatMs;
                _spaceAt = Environment.TickCount64;
                if (!repeat)
                    CancelPreparing();
                return;
            }
            (_spaceDown, _spaceAt) = (true, Environment.TickCount64);
            if (Summary is not null)
                Retry(); // the summary's main action
            else if (IsPerform && IsPlaying)
                _ = HoldAsync(() => { if (IsPlaying) Restart(); }); // no accidental stops in Perform (#40)
            else if (!IsPerform && IsPlaying && !IsWaiting)
            {
                PlayStopCommand.Execute(null); // #152: a tap pauses at once; held on, the run finishes
                _ = HoldAsync(Finish);
            }
            else if (!IsPerform && IsPaused)
                _ = HoldAsync(Finish, tap: () => PlayStopCommand.Execute(null)); // #152: a tap goes on, a hold finishes
            else
                PlayStopCommand.Execute(null);
        });
        RestartTip = Play("restart", Strings.CommandRestart, ["Home"], Restart);
        Play("previousBar", Strings.CommandPreviousBar, ["Left"], () => MoveBar(-1));
        Play("nextBar", Strings.CommandNextBar, ["Right"], () => MoveBar(1));
        TempoUpTip = Play("tempoUp", Strings.CommandTempoUp, ["OemPlus", "Add", "Shift+OemPlus"], () => ChangeTempo(1));
        TempoDownTip = Play("tempoDown", Strings.CommandTempoDown, ["OemMinus", "Subtract"], () => ChangeTempo(-1));
        MetronomeTip = Play("metronome", Strings.CommandMetronome, ["M"], () => MetronomeOn = !MetronomeOn);
        Play("back", Strings.CommandStopOrBack, ["Escape"], () =>
        {
            if (Summary is not null)
                Summary = null; // back to the coloured notes
            else
                StopOrBack();
        });
        PopOutTip = Play("popOut", Strings.CommandPopOut, ["Ctrl+Shift+O"], togglePopOut);
        MixerTip = Play("mixer", Strings.CommandMixer, ["Shift+M"], () => Mixer.ToggleCommand.Execute(null));
        ResetScoreTip = Play("resetScore", Strings.CommandResetScore, ["R"], () => Feedback.ResetCommand.Execute(null));
        DifficultyTip = Play("difficulty", Strings.CommandDifficulty, ["D"], () =>
        {
            if (!IsPerform)
                difficulty.Cycle(); // Perform is always judged at Pro
        });
        ModeTip = Play("mode", Strings.CommandPerformMode, ["P"], () => ToggleModeCommand.Execute(null));
        LoopTip = Play("loop", Strings.CommandLoop, ["L"], ToggleLoop);
        Play("loopStart", Strings.CommandLoopStart, ["A"], () => SetLoopEnd(start: true));
        Play("loopEnd", Strings.CommandLoopEnd, ["B"], () => SetLoopEnd(start: false));
        Play("loopSection", Strings.CommandLoopSection, ["Shift+L"], LoopNextSection);
        Feedback.RoundCompleted += RoundCompleted;
        Feedback.RoundStarted += RoundStarted;
        TempoTrainerTip = Play("tempoTrainer", Strings.CommandTempoTrainer, ["T"], ToggleTrainer);
        WaitModeTip = Play("waitMode", Strings.CommandWaitMode, ["W"], () =>
        {
            if (!IsPerform)
                WaitMode = !WaitMode;
        });
        Feedback.WaitAdvanced += WaitAdvanced;
        GapClickTip = Play("gapClick", Strings.CommandGapClick, ["G"], ToggleGap);
        ScrollTip = Play("scrollMode", Strings.CommandScrollMode, ["V"], () => Notation.PlayScroll = !Notation.PlayScroll);
        ScoringTip = Play("scoring", Strings.CommandScoring, ["S"], ToggleScoring);
        StrictnessTip = Play("strictness", Strings.CommandStrictness, ["Shift+D"], () => SetStrictness(IsStrict ? Strictness.Lenient : Strictness.Strict));
        Notation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NotationPreferences.PlayScroll) or nameof(NotationPreferences.ScrollSpeed))
                foreach (var name in (string[])[nameof(IsScrollMode), nameof(IsPageMode), nameof(ScrollZoom), nameof(IsScrollCompact), nameof(IsScrollNormal),
                             nameof(IsScrollWide), nameof(ShowsTimeline)])
                    OnPropertyChanged(name);
        };
        Feedback.Judged += GapJudged;
        Playback.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.CountInEveryLoop) && IsPlaying && Loop is { } loop && !IsPerform)
                StartOver(Timeline!.Measures[loop.FirstBar].StartTick); // the other way of looping
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.GapBarsOn) or nameof(PlaybackSettingsViewModel.GapBarsOff)
                or nameof(PlaybackSettingsViewModel.GapRandomPercent))
            {
                NotifyGap();
                if (Audio.IsPlaying && IsGapOn)
                    StartGap();
            }
            if (e.PropertyName is nameof(PlaybackSettingsViewModel.TrainerStepBpm) or nameof(PlaybackSettingsViewModel.TrainerCleanLoops)
                or nameof(PlaybackSettingsViewModel.TrainerSlowDownBpm) or nameof(PlaybackSettingsViewModel.TrainerBurstPercent)
                or nameof(PlaybackSettingsViewModel.TrainerCleanPerfectPercent))
            {
                OnPropertyChanged(nameof(TrainerText));
                ResetTrainer();
            }
        };
    }

    public AudioService Audio { get; }
    public PlaybackSettingsViewModel Playback { get; }
    public NotationPreferences Notation { get; }

    public IRelayCommand OpenSettingsCommand { get; }
    public IRelayCommand TogglePopOutCommand { get; }

    public string PlayTip { get; }
    public string RestartTip { get; }
    public string TempoUpTip { get; }
    public string TempoDownTip { get; }
    public string MetronomeTip { get; }
    public string PopOutTip { get; }
    public string MixerTip { get; }
    public string ResetScoreTip { get; }
    public string DifficultyTip { get; }
    public string ModeTip { get; }
    public string LoopTip { get; }
    public string TempoTrainerTip { get; }
    public string WaitModeTip { get; }
    public string GapClickTip { get; }
    public string ScrollTip { get; }

    /// <summary>The difficulty of judging (#31), shared with Settings → Practice.</summary>
    public DifficultyViewModel Difficulty { get; }

    /// <summary>Live judging, coloured noteheads and the counter bar (#29).</summary>
    public LiveFeedbackViewModel Feedback { get; }

    /// <summary>The fold-out mixer (#108).</summary>
    public MixerViewModel Mixer { get; }

    // Later issues (vision.md: the mockups are the spec).
    public string GoalTip { get; } = EditorPageViewModel.ComingWith(52);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SongDescription))]
    private Song? _song;

    /// <summary>What the exercise trains and what to look out for (#56), shown on the ⓘ next to the title.</summary>
    public string? SongDescription => Song?.Metadata.Description;

    [ObservableProperty]
    private string _songTitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTechnique), nameof(TypeText), nameof(HasType), nameof(LoopText), nameof(TempoProgress))]
    private LibraryItemType? _itemType;

    public bool HasType => ItemType is not null;
    public bool IsTechnique => ItemType == LibraryItemType.Technique;
    public string TypeText => ItemType == LibraryItemType.Song ? Strings.TypeSong : Strings.TypeTechnique;

    private PlayItem? _item;
    private int _practiceBpm;

    /// <summary>
    /// Perform (#40): the whole song at its goal tempo (a technique's BPM goal, else the original), judged at Pro, graded F–S at the
    /// end. The tempo is locked and nothing jumps; Esc stops at once, Space only when held for <see cref="StopHold"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPractice), nameof(CanChangeTempo), nameof(LoopMeasures), nameof(ShowsScore), nameof(LoopText))]
    private bool _isPerform;

    public bool IsPractice => !IsPerform;

    /// <summary>
    /// The counters, the score and the run summary (#46). Practice can hide them (S): the coloured notes and wrong hits stay, but nothing
    /// is counted or summed up, so a run is just practice. Perform always scores. Judging runs either way (the tempo trainer counts rounds).
    /// </summary>
    public bool ShowsScore => IsPerform || Playback.Scoring;

    public string ScoringTip { get; }

    [RelayCommand]
    private void ToggleScoring()
    {
        if (!IsPerform)
            Playback.Scoring = !Playback.Scoring;
    }

    public bool CanChangeTempo => !IsPerform;

    /// <summary>The tempo of a Perform run.</summary>
    public int PerformBpm => (int)Math.Round(GoalTempo);

    /// <summary>
    /// The goal tempo: a technique's BPM goal (its original tempo without one), a song's original tempo. Perform plays at it and the
    /// goal and tempo progress show it, so they always match (owner).
    /// </summary>
    public double GoalTempo => IsTechnique && _item?.BpmGoal is > 0 and var goal ? goal : OriginalBpm;

    /// <summary>The difficulty the notes are judged at: Pro in Perform, the chosen one in Practice.</summary>
    // The windows (Perform: always Pro) and the strictness of the item's practice type (#47).
    private JudgingSettings JudgingFor() => (IsPerform ? JudgingSettings.Pro : Difficulty.Settings) with { Strictness = EffectiveStrictness };

    // The exercise's own strictness (#52), else its practice type's (#47).
    private Strictness EffectiveStrictness => _item?.Strictness ?? Difficulty.StrictnessFor(IsTechnique);

    /// <summary>Saves an item's own strictness when the switch changes it (#52); set by the main window.</summary>
    public Func<int, Strictness, Task>? SaveItemStrictness { get; set; }

    /// <summary>Strict judging for the item that plays (its practice type's choice, #47): the exact pad and zone count, not only the group.</summary>
    public bool IsStrict => EffectiveStrictness == Strictness.Strict;

    public bool IsLenient => !IsStrict;

    public string StrictnessTip { get; }

    /// <summary>The Lenient / Strict switch: the exercise's own strictness when it has one (#52), else the choice for its practice type
    /// (saved, also in Settings → Practice). Not in Perform.</summary>
    [RelayCommand]
    private void SetStrictness(Strictness strictness)
    {
        if (IsPerform)
            return;
        if (_item is { Strictness: not null } item)
        {
            _item = item with { Strictness = strictness };
            _ = SaveItemStrictness?.Invoke(item.Id, strictness);
            RefreshStrictness();
        }
        else
            Difficulty.SetStrictness(IsTechnique, strictness);
    }

    private void RefreshStrictness()
    {
        Feedback.Settings = JudgingFor();
        OnPropertyChanged(nameof(IsStrict));
        OnPropertyChanged(nameof(IsLenient));
    }

    partial void OnItemTypeChanged(LibraryItemType? value) => RefreshStrictness();

    private void SetMode(bool perform)
    {
        if (!IsPlaying && !IsBetweenRounds)
            IsPerform = perform; // not in the middle of a run
    }

    [RelayCommand]
    private void Practice() => SetMode(false);

    [RelayCommand]
    private void Perform() => SetMode(true);

    [RelayCommand]
    private void ToggleMode() => SetMode(!IsPerform);

    partial void OnIsPerformChanged(bool value)
    {
        EndPause(); // #152
        Summary = null;
        if (value)
        {
            _practiceBpm = Bpm;
            _startTick = 0;
            Bpm = PerformBpm;
        }
        else if (_practiceBpm > 0)
        {
            Bpm = _practiceBpm;
        }
        Feedback.Settings = JudgingFor();
        OnPropertyChanged(nameof(DifficultyText));
    }

    /// <summary>The metronome switch, the same in Practice and Perform (#167).</summary>
    public bool MetronomeOn
    {
        get => Playback.MetronomeEnabled;
        set => Playback.MetronomeEnabled = value;
    }

    /// <summary>The difficulty shown in the toolbar: Pro, fixed, in Perform.</summary>
    public string DifficultyText => IsPerform ? Strings.PlayDifficultyPro : Difficulty.Label;

    /// <summary>
    /// The loop (#41): played bars (timeline indices, as the position shows them), set by dragging over bars, A / B at the cursor or
    /// a section; null = off. Practice only. Play starts at its first bar; changing it while playing starts over there.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoopOn), nameof(LoopText), nameof(LoopMeasures))]
    private PlayLoop? _loop;

    private PlayLoop? _lastLoop; // L brings it back
    private LoopRange? _playingLoop;

    /// <summary>The loop of the run that plays now (null without one); the dev hit simulator follows its rounds.</summary>
    internal LoopRange? PlayingLoop => _playingLoop;
    private readonly List<JudgingTally> _loopRounds = [];

    public bool IsLoopOn => Loop is not null;

    /// <summary>The written bars the notation marks as the loop (none in Perform, where it does not apply).</summary>
    public IReadOnlyList<int>? LoopMeasures => Loop is { } loop && !IsPerform && Timeline is { } timeline
        ? Enumerable.Range(loop.FirstBar, loop.LastBar - loop.FirstBar + 1).Select(i => timeline.Measures[i].WrittenIndex).ToList()
        : null;

    /// <summary>"⟲ A–B · bars 3–4", "⟲ Verse · bars 1–8" or "Off".</summary>
    public string LoopText => Loop is { } loop ? "⟲ " + (loop.Section ?? Strings.PlayLoopAB) + " · " + BarsText(loop.FirstBar, loop.LastBar)
        : IsTechnique && !IsPerform ? Strings.PlayLoopExercise : Strings.PlayLoopOff; // a technique loops by itself (#56 feedback)

    /// <summary>The last complete round of the loop: "Loop 3 · 96 %" (empty until one is done).</summary>
    [ObservableProperty]
    private string _loopRoundText = "";

    /// <summary>The sections to loop (the loop's menu), with their played bars.</summary>
    public IReadOnlyList<LoopChoice> LoopSections { get; private set; } = [];

    public bool HasSections => LoopSections.Count > 0;

    private static string BarsText(int first, int last) => first == last
        ? string.Format(CultureInfo.CurrentCulture, LoopBarFormat, first + 1)
        : string.Format(CultureInfo.CurrentCulture, LoopBarsFormat, first + 1, last + 1);

    partial void OnLoopChanged(PlayLoop? value)
    {
        if (value is not null)
            _lastLoop = value;
        if (!IsPlaying)
            EndPause(); // #152: a paused run ends with the old loop
        if ((IsPlaying || IsBetweenRounds) && !IsPerform)
            StartOver(value is { } loop ? Timeline!.Measures[loop.FirstBar].StartTick : BarStart(NowTick()));
        else if (value is { } stopped && Timeline is { } timeline)
            _startTick = timeline.Measures[stopped.FirstBar].StartTick;
    }

    [RelayCommand]
    private void ToggleLoop()
    {
        if (!IsPerform)
            Loop = Loop is null ? _lastLoop ?? LoopAtCursor() : null;
    }

    [RelayCommand]
    private void LoopOff() => Loop = null;

    /// <summary>A / B: the loop starts / ends at the bar of the cursor (the other end stays unless it would come first).</summary>
    public void SetLoopEnd(bool start)
    {
        if (IsPerform || Timeline is not { Measures.Count: > 0 })
            return;
        var bar = CursorBar();
        var (first, last) = Loop is { } loop ? (loop.FirstBar, loop.LastBar) : (bar, bar);
        Loop = start ? new PlayLoop(bar, Math.Max(bar, last), null) : new PlayLoop(Math.Min(first, bar), bar, null);
    }

    /// <summary>Loops the written bars <paramref name="from"/> to <paramref name="to"/> (dragged over in the notation; either order).</summary>
    public void LoopWrittenBars(int from, int to)
    {
        if (IsPerform || Timeline is not { Measures.Count: > 0 } timeline)
            return;
        var first = timeline.Measures.ToList().FindIndex(m => m.WrittenIndex == Math.Min(from, to));
        var last = first < 0 ? -1 : timeline.Measures.ToList().FindIndex(first, m => m.WrittenIndex == Math.Max(from, to));
        if (first >= 0 && last >= 0)
            Loop = new PlayLoop(first, last, null);
    }

    [RelayCommand]
    private void LoopSection(LoopChoice? choice)
    {
        if (!IsPerform && choice is not null)
            Loop = choice.Loop;
    }

    /// <summary>Shift+L: the section after the looped one (the first after the last).</summary>
    private void LoopNextSection()
    {
        if (IsPerform || LoopSections.Count == 0)
            return;
        var index = LoopSections.ToList().FindIndex(s => s.Loop == Loop);
        Loop = LoopSections[(index + 1) % LoopSections.Count].Loop;
    }

    private int CursorBar() => NotationCursor.PlayedAt(Timeline!, Math.Max(0, NowTick()));

    // L without a loop before: the section the cursor is in, else its bar.
    private PlayLoop LoopAtCursor()
    {
        var bar = CursorBar();
        return LoopSections.FirstOrDefault(s => s.Loop.FirstBar <= bar && bar <= s.Loop.LastBar)?.Loop ?? new PlayLoop(bar, bar, null);
    }

    private static List<LoopChoice> SectionsOf(Song song, Timeline timeline)
    {
        var bars = timeline.Measures.ToList();
        var choices = new List<LoopChoice>();
        foreach (var section in song.Sections)
        {
            var first = bars.FindIndex(m => m.WrittenIndex == section.FirstMeasure);
            var last = first < 0 ? -1 : bars.FindIndex(first, m => m.WrittenIndex == section.LastMeasure);
            if (first >= 0 && last >= first)
                choices.Add(new LoopChoice(new PlayLoop(first, last, section.Name), section.Name + " · " + BarsText(first, last)));
        }
        return choices;
    }

    // The ticks a loop plays; seamless unless a count-in comes before every round.
    private LoopRange? RangeOf(PlayLoop? loop) =>
        loop is null || IsPerform || Timeline is not { } timeline ? null
            : new LoopRange(timeline.Measures[loop.FirstBar].StartTick,
                loop.LastBar + 1 < timeline.Measures.Count ? timeline.Measures[loop.LastBar + 1].StartTick : timeline.TotalTicks,
                !Playback.CountInEveryLoop);

    /// <summary>A clean loop round needs at least this share of Perfect notes (#131, the tempo trainer option).</summary>
    private double CleanPerfectShare => (double)Playback.TrainerCleanPerfectPercent / 100;

    // A Perform run of rounds: the last one is heard now, so the transport plays on to the end after it and the run is graded. Its
    // start, not the end of judging the round before (that comes just before the jump back), decides.
    internal void RoundStarted(int round)
    {
        if (_playingLoop is not { Rounds: { } rounds })
            return;
        LoopRoundText = string.Format(CultureInfo.CurrentCulture, PerformRoundFormat, Math.Min(round + 1, rounds), rounds);
        if (round >= rounds - 1)
            Audio.IsLooping = false;
    }

    internal void RoundCompleted(JudgingTally round)
    {
        _loopRounds.Add(round);
        var text = string.Format(CultureInfo.CurrentCulture, LoopRoundFormat, _loopRounds.Count, RunSummaryViewModel.Percent(100 * (round.Accuracy ?? 0)));
        var clean = round.IsCleanRound(CleanPerfectShare);
        if (_playingLoop is not { Rounds: not null })
            LoopRoundText = clean ? text + " ✓" : text; // Perform shows "Round 3 of 8" from the start of each round
        // #53: a round of a loop over a whole song is a run of its pass rule (at the tempo it was played at). An exercise has no pass rule in
        // Practice (owner, #56): its tempo progression does that, and each step passed is its progress.
        if (!IsTechnique && _playingLoop is { FromTick: 0 } whole && Timeline is { } timeline && whole.UntilTick >= timeline.TotalTicks)
            CountPass(round);
        if (_trainer is { } trainer && !IsPerform)
        {
            Bpm = trainer.RoundDone(clean);
            UpdateTrainerStatus();
            if (trainer.PassedBpm is { } passed && passed > (_bestClean ?? 0))
                RecordProgress(passed);
        }
    }

    /// <summary>
    /// A technique in Practice plays round after round until stopped (owner feedback on #56: one bar and then the summary is no
    /// practice): without a loop of its own, the whole exercise loops, each round a run of the pass rule. Practice never ends by
    /// itself; whether an exercise is completed is decided in Perform (owner). Songs and Perform play once.
    /// </summary>
    private LoopRange? ExerciseLoop() => IsTechnique && !IsPerform && Timeline is { Measures.Count: > 0 } timeline
        ? RangeOf(new PlayLoop(0, timeline.Measures.Count - 1, null))
        : null;

    /// <summary>Tempo progress towards the goal, as in the library (owner): the best clean tempo of the item (#53).</summary>
    public TempoProgress TempoProgress => new(_bestClean, GoalTempo, IsTechnique);

    // The pass rule of the item that plays (#53): its runs in a row at one tempo; reset with another item.
    private PassTracker _pass = new(PassRule.Default);
    private bool _runTempoChanged;

    /// <summary>
    /// Perform of a technique plays its rounds back to back and grades them together (owner feedback on #56: a single bar decides
    /// nothing): as many rounds as its pass rule's runs, and at least <see cref="PerformMinBars"/> bars. Songs perform once.
    /// </summary>
    public int PerformRounds => IsPerform && IsTechnique && Timeline is { Measures.Count: > 0 } timeline
        ? Math.Max(_pass.Rule.Runs, (PerformMinBars + timeline.Measures.Count - 1) / timeline.Measures.Count)
        : 1;

    public const int PerformMinBars = 8;

    private LoopRange? PerformLoop() => PerformRounds > 1 && Timeline is { } timeline
        ? new LoopRange(0, timeline.TotalTicks, Seamless: true, PerformRounds)
        : null;
    private double? _bestClean;

    /// <summary>Saves a tempo at which the pass rule held (#53); set by the main window.</summary>
    public Func<int, double, Task>? RecordClean { get; set; }

    // A tempo passed (a step of the progression, or the pass rule of a song): the item's best clean tempo, saved, shown as its progress.
    private void RecordProgress(double bpm)
    {
        _bestClean = bpm;
        if (_item is { } item)
            _ = RecordClean?.Invoke(item.Id, bpm);
        OnPropertyChanged(nameof(GoalText));
        OnPropertyChanged(nameof(TempoProgress));
    }

    // A complete run (or round) at the current tempo for the pass rule.
    internal void CountPass(JudgingTally run)
    {
        if (_pass.Add(run, Bpm) && Bpm > (_bestClean ?? 0))
            RecordProgress(Bpm);
        OnPropertyChanged(nameof(PassStatusText));
    }

    /// <summary>"2 of 3 clean runs at 80 BPM", "✓ 80 BPM reached"; empty before the first complete run (#53).</summary>
    public string PassStatusText => _pass.Bpm is not { } bpm ? ""
        : _pass.Reached ? string.Format(CultureInfo.CurrentCulture, PassReachedFormat, bpm)
        : string.Format(CultureInfo.CurrentCulture, PassStatusFormat, _pass.CleanInARow, _pass.Rule.Runs, bpm);

    /// <summary>The page the play view goes back to ("Library", "Courses", "Editor"); set by the main window when it opens.</summary>
    [ObservableProperty]
    private string _backText = Strings.PlayBackToLibrary;

    /// <summary>"Goal 90 BPM · best clean 76 BPM" (mockup 01); a song's goal is its original tempo (#52, #53).</summary>
    public string GoalText
    {
        get
        {
            if (ItemType is null)
                return "";
            var g = GoalTempo;
            var text = string.Format(CultureInfo.CurrentCulture, GoalFormat, Math.Round(g));
            return _bestClean is { } best ? text + " · " + string.Format(CultureInfo.CurrentCulture, BestCleanFormat, Math.Round(best)) : text;
        }
    }

    /// <summary>The pass rule card of the run summary (#53, mockup 04), at the tempo of the run; null when no complete run counted at it.</summary>
    internal PassCard? PassCardFor(int bpm)
    {
        if (_pass.Bpm != bpm)
            return null;
        var culture = CultureInfo.CurrentCulture;
        var rule = _pass.Rule;
        return new PassCard(string.Format(culture, PassTitleFormat, bpm),
            string.Format(culture, PassDetailFormat, Math.Round(rule.MinAccuracy * 100), rule.MaxMissed, rule.Runs),
            _pass.Reached ? string.Format(culture, PassReachedFormat, bpm) : string.Format(culture, PassProgressFormat, _pass.CleanInARow, rule.Runs),
            Math.Min(1.0, (double)_pass.CleanInARow / rule.Runs), _pass.Reached);
    }

    /// <summary>
    /// The tempo trainer (#42): Step raises the tempo after clean loop rounds (optionally lowers it after a failed one), Burst
    /// alternates rounds above the target with rounds at it. It works on the loop (switching it on loops the whole song without one)
    /// and keeps its tempo across Play / Stop until its settings or the song change. Practice only.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrainerText), nameof(IsTrainerOn), nameof(IsTrainerStep), nameof(IsTrainerBurst))]
    private TempoTrainerMode _trainerMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrainerText))]
    private decimal _trainerStartBpm = 80;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrainerText))]
    private decimal _trainerTargetBpm = 100;

    private TempoTrainer? _trainer;
    private TempoTrainerMode _lastTrainerMode = TempoTrainerMode.Step; // T brings it back

    public bool IsTrainerOn => TrainerMode != TempoTrainerMode.Off;
    public bool IsTrainerStep => TrainerMode == TempoTrainerMode.Step;
    public bool IsTrainerBurst => TrainerMode == TempoTrainerMode.Burst;

    /// <summary>The trainer's tempo range: 25–200 % of the original tempo.</summary>
    public decimal TrainerMinBpm => Math.Max(MinBpm, (int)Math.Round(OriginalBpm * 0.25));
    public decimal TrainerMaxBpm => Math.Min(MaxBpm, (int)Math.Round(OriginalBpm * 2));

    /// <summary>"↗ +2 BPM after 2 clean loops → 90", "⇅ +10 % ↔ 90" or "Off".</summary>
    public string TrainerText => TrainerMode switch
    {
        TempoTrainerMode.Step => string.Format(CultureInfo.CurrentCulture, TrainerStepFormat, Playback.TrainerStepBpm, Playback.TrainerCleanLoops, TrainerTargetBpm),
        TempoTrainerMode.Burst => string.Format(CultureInfo.CurrentCulture, TrainerBurstFormat, Playback.TrainerBurstPercent, TrainerTargetBpm),
        _ => Strings.PlayTempoTrainerOff,
    };

    /// <summary>Where the trainer is: "84 BPM · 1 of 2 clean", "Goal reached ✓", "99 BPM · burst round".</summary>
    [ObservableProperty]
    private string _trainerStatusText = "";

    [RelayCommand]
    private void SetTrainerMode(TempoTrainerMode mode)
    {
        if (!IsPerform)
            TrainerMode = mode;
    }

    private void ToggleTrainer() => SetTrainerMode(IsTrainerOn ? TempoTrainerMode.Off : _lastTrainerMode);

    partial void OnTrainerModeChanged(TempoTrainerMode value)
    {
        if (value != TempoTrainerMode.Off)
        {
            _lastTrainerMode = value;
            if (Loop is null && !IsTechnique && Timeline is { Measures.Count: > 0 } timeline)
                Loop = new PlayLoop(0, timeline.Measures.Count - 1, null); // the trainer counts loop rounds (an exercise loops anyway)
        }
        ResetTrainer();
    }

    partial void OnTrainerStartBpmChanged(decimal value) => ResetTrainer();

    partial void OnTrainerTargetBpmChanged(decimal value) => ResetTrainer();

    // New settings: the trainer starts over (at once while playing).
    private void ResetTrainer()
    {
        _trainer = TrainerMode == TempoTrainerMode.Off ? null : new TempoTrainer(new TempoTrainerSettings(TrainerMode, (int)TrainerStartBpm,
            (int)TrainerTargetBpm, (int)Playback.TrainerStepBpm, Math.Max(1, (int)Playback.TrainerCleanLoops), (int)Playback.TrainerSlowDownBpm,
            (int)Playback.TrainerBurstPercent, Math.Max(1, (int)Playback.TrainerFailedLoops), (int)TrainerMinBpm));
        UpdateTrainerStatus();
        if (_trainer is { } trainer && IsPlaying && !IsPerform)
            Bpm = trainer.Bpm;
    }

    private void UpdateTrainerStatus()
    {
        var culture = CultureInfo.CurrentCulture;
        TrainerStatusText = _trainer switch
        {
            null => "",
            { GoalReached: true } => Strings.PlayTrainerGoal,
            { Settings.Mode: TempoTrainerMode.Burst } t => string.Format(culture, t.Bpm > t.Settings.TargetBpm ? TrainerBurstRoundFormat : TrainerTargetRoundFormat, t.Bpm),
            var t => string.Format(culture, TrainerStatusFormat, t.Bpm, t.CleanInARow, t.Settings.CleanLoops)
                + (t.Failed > 0 && t.Settings.SlowDownBpm > 0 ? string.Format(culture, TrainerFailedFormat, t.Failed, t.Settings.FailedLoops) : ""),
        };
    }

    /// <summary>
    /// Gap click (#44): the metronome leaves bars out in a pattern, at random or progressively (more the better the player stays in
    /// time there), or clicks only some beats. Whether a bar is silent is decided when the bar before it starts and written into the
    /// metronome ahead; the judgements are sorted into silent and clicked bars for the drift shown next to the button and in the
    /// summary. Practice only; on for the session (G), the patterns are saved.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GapText), nameof(IsGapPattern), nameof(IsGapRandom), nameof(IsGapProgressive), nameof(IsGapBeats))]
    private bool _isGapOn;

    public bool IsGapPattern => IsGapOn && Playback.GapMode == GapClickMode.Pattern;
    public bool IsGapRandom => IsGapOn && Playback.GapMode == GapClickMode.Random;
    public bool IsGapProgressive => IsGapOn && Playback.GapMode == GapClickMode.Progressive;
    public bool IsGapBeats => IsGapOn && Playback.GapMode == GapClickMode.Beats;

    /// <summary>"2 on · 2 off", "Random 30 %", "Progressive", "Beats 2 &amp; 4" or "Off".</summary>
    public string GapText => !IsGapOn ? Strings.PlayTempoTrainerOff : Playback.GapMode switch
    {
        GapClickMode.Pattern => string.Format(CultureInfo.CurrentCulture, GapPatternFormat, Playback.GapBarsOn, Playback.GapBarsOff),
        GapClickMode.Random => string.Format(CultureInfo.CurrentCulture, GapRandomFormat, Playback.GapRandomPercent),
        GapClickMode.Progressive => Strings.PlayGapModeProgressive,
        _ => Playback.GapBeats switch
        {
            GapBeats.One => Strings.PlayGapBeatsOne,
            GapBeats.OneAndThree => Strings.PlayGapBeatsOneThree,
            _ => Strings.PlayGapBeatsTwoFour,
        },
    };

    /// <summary>The drift so far: "silent −14 ms · clicked +2 ms" (progressive: how many of every four bars are silent first).</summary>
    [ObservableProperty]
    private string _gapStatusText = "";

    private GapClick? _gap;
    private bool[] _silentBars = []; // what the metronome plays next, per played bar
    private bool[] _heardSilent = []; // whether the bar as it is heard now is silent
    private int _gapBars; // bars since the gap click started (loop rounds counted on)
    private int _gapLastBar = -1;
    private double _gapLastTick;
    private JudgingTally _gapSilent = new();
    private JudgingTally _gapClicked = new();
    private JudgingTally _gapCycle = new();
    private bool _gapUsed; // in this run: the summary compares

    [RelayCommand]
    private void SetGapMode(GapClickMode mode)
    {
        if (IsPerform)
            return;
        if (mode != GapClickMode.Off)
            Playback.GapMode = mode;
        IsGapOn = mode != GapClickMode.Off;
        NotifyGap();
    }

    [RelayCommand]
    private void SetGapBeats(GapBeats beats)
    {
        Playback.GapBeats = beats;
        NotifyGap();
    }

    private void ToggleGap()
    {
        if (!IsPerform)
            IsGapOn = !IsGapOn;
    }

    partial void OnIsGapOnChanged(bool value)
    {
        if (Audio.IsPlaying && !IsPerform)
            StartGap(); // at once, from the next bar
    }

    private void NotifyGap()
    {
        foreach (var name in (string[])[nameof(GapText), nameof(IsGapPattern), nameof(IsGapRandom), nameof(IsGapProgressive), nameof(IsGapBeats)])
            OnPropertyChanged(name);
    }

    private GapClickSettings GapSettings => new(Playback.GapMode, (int)Playback.GapBarsOn, (int)Playback.GapBarsOff, (int)Playback.GapRandomPercent, Playback.GapBeats);

    // A run starts (or the gap click is switched while it plays): every bar clicks until decided otherwise.
    private void StartGap()
    {
        _gap = IsGapOn && !IsPerform ? new GapClick(GapSettings) : null;
        _gapUsed |= _gap is { Settings.Mode: not GapClickMode.Beats };
        var count = Timeline?.Measures.Count ?? 0;
        (_silentBars, _heardSilent, _gapBars, _gapLastBar, _gapCycle) = (new bool[count], new bool[count], -1, -1, new JudgingTally());
        Audio.SetGapClick(_gap is { Settings.Mode: not GapClickMode.Beats } ? _silentBars : null, _gap?.BeatMask ?? 0);
        UpdateGapStatus();
    }

    private void StopGap()
    {
        _gap = null;
        Audio.SetGapClick(null, 0);
    }

    // A bar starts to be heard (also the same bar again in a one-bar loop): it counts, and the bar after it is decided.
    internal void GapBarEntered(int bar, double tick)
    {
        if (_gap is not { } gap || bar >= _silentBars.Length || (bar == _gapLastBar && tick >= _gapLastTick))
        {
            _gapLastTick = tick;
            return;
        }
        (_gapLastBar, _gapLastTick) = (bar, tick);
        _gapBars++;
        _heardSilent[bar] = _silentBars[bar];
        if (_gapBars > 0 && _gapBars % GapClick.Cycle == 1)
        {
            gap.CycleDone(_gapCycle, Feedback.Settings); // the four bars before are judged by now
            _gapCycle = new JudgingTally();
        }
        var next = _playingLoop is not null && Loop is { } loop && bar == loop.LastBar ? loop.FirstBar : bar + 1;
        if (next < _silentBars.Length)
            _silentBars[next] = gap.IsSilent(_gapBars + 1);
        UpdateGapStatus();
    }

    // Notes count for the bar as it was heard; an early hit for the bar ahead counts for that one.
    private void GapJudged(Judgement judgement)
    {
        if (_gap is null || !judgement.IsNoteRating || judgement.Note?.Source is not { } source || source.Measure.PlayedIndex >= _heardSilent.Length)
            return;
        var bar = source.Measure.PlayedIndex;
        var silent = bar != _gapLastBar && judgement.OffsetMs < 0 ? _silentBars[bar] : _heardSilent[bar];
        (silent ? _gapSilent : _gapClicked).Add(judgement);
        if (silent)
            _gapCycle.Add(judgement);
        UpdateGapStatus();
    }

    private void UpdateGapStatus()
    {
        var culture = CultureInfo.CurrentCulture;
        var drift = _gapSilent.Offsets is null ? "" : string.Format(culture, GapStatusFormat, Drift(_gapSilent), Drift(_gapClicked));
        var level = _gap is { Settings.Mode: GapClickMode.Progressive } p ? string.Format(culture, GapLevelFormat, p.Level) : "";
        GapStatusText = string.Join(" · ", new[] { level, drift }.Where(s => s.Length > 0));
    }

    // "−14 ms, rushing" or "—".
    private static string Drift(JudgingTally tally) => tally.Offsets is { } o
        ? LiveFeedbackViewModel.Ms(o.MeanMs) + ", " + (Math.Abs(o.MeanMs) < LiveFeedbackViewModel.OnTimeMs ? Strings.PlayOnTime : o.MeanMs < 0 ? Strings.PlayRushing : Strings.PlayDragging)
        : "—";

    /// <summary>
    /// Scroll mode (#45, mockup 02): one staff scrolls past a fixed play line, with a timeline of the sections and a hint at the next
    /// one; switchable with the page mode at any time (V), saved. The scroll speed widens or narrows the bars.
    /// </summary>
    public bool IsScrollMode => Notation.PlayScroll;

    public bool IsPageMode => !Notation.PlayScroll;

    public bool IsScrollCompact => Notation.ScrollSpeed == ScrollSpeed.Compact;
    public bool IsScrollNormal => Notation.ScrollSpeed == ScrollSpeed.Normal;
    public bool IsScrollWide => Notation.ScrollSpeed == ScrollSpeed.Wide;

    /// <summary>The notation's zoom in scroll mode: the scroll speed.</summary>
    public double ScrollZoom => !IsScrollMode ? 1.0 : Notation.ScrollSpeed switch
    {
        ScrollSpeed.Compact => 0.8,
        ScrollSpeed.Wide => 1.3,
        _ => 1.0,
    };

    [RelayCommand]
    private void PageMode() => Notation.PlayScroll = false;

    [RelayCommand]
    private void ScrollMode() => Notation.PlayScroll = true;

    [RelayCommand]
    private void SetScrollSpeed(ScrollSpeed speed) => Notation.ScrollSpeed = speed;

    /// <summary>The song's sections in played order with the bars between them, for the timeline over the scrolling staff.</summary>
    public IReadOnlyList<TimelineSegment> Segments { get; private set; } = [];

    public bool ShowsTimeline => IsScrollMode && Segments.Count > 0;

    /// <summary>"Next: Chorus in 3 bars" (scroll mode); empty after the last section.</summary>
    [ObservableProperty]
    private string _nextSectionText = "";

    /// <summary>The section the cursor is in (scroll mode's header).</summary>
    [ObservableProperty]
    private string _currentSectionText = "";

    private string?[] _barSections = []; // per played bar: its section (a repeat plays its bars' section again)

    // Played bars in a row with the same section make one part of the timeline; the same name has the same colour (both choruses).
    private static List<TimelineSegment> SegmentsOf(string?[] sections)
    {
        var segments = new List<TimelineSegment>();
        var colours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var bar = 0; bar < sections.Length;)
        {
            var name = sections[bar];
            var end = bar;
            while (end + 1 < sections.Length && sections[end + 1] == name)
                end++;
            var colour = -1;
            if (name is not null && !colours.TryGetValue(name, out colour))
                colours[name] = colour = colours.Count;
            segments.Add(new TimelineSegment(name ?? "", end - bar + 1, colour));
            bar = end + 1;
        }
        return segments.Any(s => s.Colour >= 0) ? segments : [];
    }

    private static string?[] BarSections(Song song, Timeline timeline) =>
        timeline.Measures.Select(m => song.Sections.FirstOrDefault(s => s.FirstMeasure <= m.WrittenIndex && m.WrittenIndex <= s.LastMeasure)?.Name).ToArray();

    private void UpdateSections(int played)
    {
        if (played >= _barSections.Length)
            return;
        var current = _barSections[played];
        CurrentSectionText = current ?? "";
        var next = Array.FindIndex(_barSections, played + 1, b => b is not null && b != current);
        NextSectionText = next < 0 ? ""
            : next - played == 1 ? string.Format(CultureInfo.CurrentCulture, NextSectionOneFormat, _barSections[next])
            : string.Format(CultureInfo.CurrentCulture, NextSectionFormat, _barSections[next], next - played);
    }

    // A loop change while playing: the run ends without a summary and plays again from the new start (count-in first).
    private void StartOver(long fromTick)
    {
        EndWait(summary: false);
        _stoppedByUser = true;
        _abandoned = true;
        StoreRun(_runClock?.Elapsed ?? TimeSpan.Zero, null); // the run so far is stored; the next one starts
        Audio.Stop();
        _startTick = fromTick;
        PlayStopCommand.Execute(null);
    }

    // #234: Space is still down since it started playing (the view reports the release), and when it came last. Windows repeats a key
    // first after up to a second.
    private bool _spaceDown;
    private long _spaceAt;
    private const long FirstRepeatMs = 1100;

    /// <summary>How long Space must be held to stop a Perform run.</summary>
    public static readonly TimeSpan StopHold = TimeSpan.FromSeconds(1);

    internal TimeSpan StopHoldTime { get; set; } = StopHold;

    private int _hold;

    // #151: a hold that stopped the run swallows the key repeats of the same press (each would start a new run) until Space is
    // released. Without a key-up (the focus moved meanwhile) a press after a pause counts again.
    private bool _swallowSpace;
    private long _lastSpaceMs = long.MinValue / 2;
    private const long KeyRepeatGapMs = 500;

    private bool IsKeyRepeatAfterHold()
    {
        var now = Environment.TickCount64;
        var repeat = now - _lastSpaceMs < KeyRepeatGapMs;
        _lastSpaceMs = now;
        if (_swallowSpace && repeat)
            return true;
        _swallowSpace = false;
        return false;
    }

    /// <summary>Space is held down: to stop a Perform run ("Hold to stop" shows) or to finish a Practice run (#152).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPausedHint), nameof(ShowsFinishHold))]
    private bool _isHolding;

    private Action? _tap;

    // Space held for <see cref="StopHoldTime"/> runs <paramref name="held"/>; released before, <paramref name="tap"/> (if any). Key repeats
    // while Space stays down do not restart the wait; the view reports the release.
    private async Task HoldAsync(Action held, Action? tap = null)
    {
        if (IsHolding)
            return;
        var hold = ++_hold;
        IsHolding = true;
        _tap = tap;
        await Task.Delay(StopHoldTime);
        if (hold == _hold && IsHolding)
        {
            IsHolding = false;
            _tap = null;
            _swallowSpace = true;
            held();
        }
    }

    /// <summary>Space was released (from the view): a short tap does not stop a Perform run; in Practice it goes on with a paused run (#152).</summary>
    public void ReleaseHold()
    {
        _hold++;
        _spaceDown = false;
        _swallowSpace = false;
        if (!IsHolding)
            return;
        IsHolding = false;
        var tap = _tap;
        _tap = null;
        tap?.Invoke();
    }

    /// <summary>Stores a Perform grade with the library item (set by the main window).</summary>
    public Func<int, PerformGrade, double, Task>? RecordPerform { get; set; }

    public Timeline? Timeline { get; private set; }

    /// <summary>A run is going: playback, or a wait mode run (which plays nothing).</summary>
    public bool IsPlaying => Audio.IsPlaying || IsWaiting;

    /// <summary>Play was pressed and waits for something (#234): the card says what; Space, Esc or the play button cancels.</summary>
    public bool IsPreparing => Audio.IsPreparing;

    // A run goes on, but its next round waits for something (#234: the recording at the trainer's new tempo): nothing sounds just now.
    private bool IsBetweenRounds => IsPreparing && Feedback.IsActive;

    /// <summary>The card over the notes that says what Play waits for (#234); set by the main window.</summary>
    public PreparationViewModel? Preparation { get; set; }

    /// <summary>The backing track is being stretched while the song plays or is stopped; while Play waits for it the card says so.</summary>
    public bool ShowsBackingPreparing => Audio.BackingPreparing && !IsPreparing;

    /// <summary>Cancels what Play waits for (#234). A run going on (the next round of a loop at a new tempo) ends with its summary.</summary>
    public void CancelPreparing()
    {
        if (!IsPreparing)
            return;
        _stoppedByUser = true;
        Audio.Stop();
    }

    /// <summary>The backing track being stretched for the tempo, with how far it is (#190).</summary>
    public string BackingPreparingText => string.Format(System.Globalization.CultureInfo.CurrentCulture, BackingPreparingFormat, Audio.BackingProgress);

    private static readonly System.Text.CompositeFormat BackingPreparingFormat = System.Text.CompositeFormat.Parse(Strings.BackingPreparingProgress);

    /// <summary>
    /// Wait mode (#43): Play starts a run that waits at each note or chord until its pads are hit (any time, only the pads count),
    /// then the cursor moves on to the next one at the practice tempo. Silent: nothing plays and nothing is timed. It keeps to the
    /// loop (round after round) or runs from the start bar to the end. Practice only; switching it while running starts over.
    /// </summary>
    [ObservableProperty]
    private bool _waitMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaying))]
    private bool _isWaiting;

    /// <summary>What the cursor waits for: "Play: Hi-hat + Kick".</summary>
    [ObservableProperty]
    private string _waitText = "";

    private long? _waitUntil;
    private double _moveFromTick;
    private double _moveToTick;
    private TempoMap? _moveMap;
    private readonly System.Diagnostics.Stopwatch _moveClock = new();
    private readonly System.Diagnostics.Stopwatch _waitRunClock = new();

    partial void OnWaitModeChanged(bool value)
    {
        if (IsPlaying && !IsPerform)
            StartOver(BarStart(NowTick())); // the other kind of run from the bar of the cursor
        else
        {
            EndPause(); // #152: the paused run ends; the next Play starts the other kind
            if (value && IsPreparing && !IsPerform)
                StartOver(BarStart(NowTick())); // #234: wait mode plays nothing, so it waits for nothing: it starts at once
        }
    }

    private void BeginWait(Song song, Timeline timeline)
    {
        Summary = null;
        _abandoned = false;
        var loop = RangeOf(Loop) ?? ExerciseLoop();
        _startTick = loop?.FromTick ?? _startTick;
        _runStartTick = _startTick;
        _waitUntil = loop?.UntilTick;
        _loopRounds.Clear();
        LoopRoundText = "";
        Feedback.BeginRun();
        _waitRunClock.Restart();
        NewRun(_waitRunClock);
        StartWaitRound(song, timeline, _startTick);
        IsWaiting = true;
    }

    private void StartWaitRound(Song song, Timeline timeline, long fromTick)
    {
        Feedback.StartWait(song, timeline, fromTick, _waitUntil);
        _moveFromTick = _moveToTick = Feedback.Wait?.Current?[0].Tick ?? fromTick; // the cursor waits at the first chord
        _moveClock.Reset();
        UpdateWaitText();
    }

    // The chord was played: the cursor moves on to the next one at the practice tempo; after the last, the loop starts again or the run ends.
    private void WaitAdvanced()
    {
        if (Feedback.Wait is not { } wait || Song is not { } song || Timeline is not { } timeline)
            return;
        if (wait.IsComplete)
        {
            if (_waitUntil is not null)
                StartWaitRound(song, timeline, _runStartTick); // the loop (or the exercise, #56 feedback) again
            else
                EndWait(summary: true);
            return;
        }
        _moveFromTick = WaitCursorTick();
        _moveToTick = wait.Current![0].Tick;
        _moveMap = timeline.TempoMap.Scaled(Bpm / OriginalBpm);
        _moveClock.Restart();
        UpdateWaitText();
    }

    private void EndWait(bool summary)
    {
        if (!IsWaiting)
            return;
        if (!summary)
            StoreRun(_waitRunClock.Elapsed, null); // left without a summary: its time still counts (#57)
        var tick = WaitCursorTick();
        IsWaiting = false;
        Feedback.Stop();
        WaitText = "";
        _startTick = BarStart(tick);
        if (summary)
            ShowSummary(_waitRunClock.Elapsed);
    }

    private double WaitCursorTick() =>
        _moveClock.IsRunning && _moveMap is { } map ? Math.Min(_moveToTick, map.ToTicks(map.ToSeconds(_moveFromTick) + _moveClock.Elapsed.TotalSeconds)) : _moveToTick;

    private void UpdateWaitText() =>
        WaitText = Feedback.Wait?.Open.ToList() is { Count: > 0 } open
            ? string.Format(CultureInfo.CurrentCulture, WaitForFormat, string.Join(" + ", open.Select(n => NoteText.Instrument(n.Instrument))))
            : "";

    // The song position of the moment: the wait cursor, the heard position while playing, else the start bar.
    private double NowTick() => IsWaiting ? WaitCursorTick() : Audio.IsPlaying ? Audio.HeardTick() : _startTick;

    /// <summary>Practice tempo in BPM (the song's first tempo scaled).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private int _bpm = 120;

    /// <summary>The tempo box (#116): typed freely, applied with Enter or when it loses focus (<see cref="CommitBpmText"/>).</summary>
    [ObservableProperty]
    private string _bpmText = "120";

    // Every tempo change (box, − / +, keys, opening a song) goes through here.
    partial void OnBpmChanged(int value)
    {
        BpmText = value.ToString(CultureInfo.CurrentCulture);
        if (_trainer is { } trainer && !IsPerform && trainer.Bpm != value)
        {
            trainer.MoveTo(value); // set by hand (#56): the trainer goes on from there
            UpdateTrainerStatus();
        }
        if (Song is not null)
            Audio.TempoFactor = value / OriginalBpm;
        if (IsPlaying || IsPaused)
            _runTempoChanged = true; // a run with two tempi does not count for the pass rule (#53)
        if (Feedback.IsActive)
            StartJudging(JudgeFrom(), resume: true); // the notes ahead at the new tempo; those decided stay (#130)
    }

    /// <summary>Applies the typed tempo (clamped to <see cref="MinBpm"/>–<see cref="MaxBpm"/>); anything else restores the current one.</summary>
    public void CommitBpmText()
    {
        if (IsPerform)
        {
            BpmText = Bpm.ToString(CultureInfo.CurrentCulture); // locked in Perform
            return;
        }
        if (int.TryParse(BpmText.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var bpm))
            Bpm = Math.Clamp(bpm, MinBpm, MaxBpm);
        BpmText = Bpm.ToString(CultureInfo.CurrentCulture);
    }

    public double OriginalBpm => Song?.InitialTempoBpm ?? 120;

    /// <summary>"75 % of goal 80" for an exercise (the goal Perform plays at, owner #56), "100 % of 96" (the original) for a song.</summary>
    public string PercentText => IsTechnique
        ? string.Format(CultureInfo.CurrentCulture, PercentGoalFormat, 100.0 * Bpm / GoalTempo, GoalTempo)
        : string.Format(CultureInfo.CurrentCulture, PercentFormat, 100.0 * Bpm / OriginalBpm, OriginalBpm);

    /// <summary>The run summary (#30) after a run with hits; null while playing or after it was closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSummary))]
    private RunSummaryViewModel? _summary;

    public bool ShowsSummary => Summary is not null;

    [ObservableProperty]
    private string _positionText = "";

    [ObservableProperty]
    private BeatPulse _pulse;

    public string SubdivisionLabel => "♪ " + Playback.SelectedSubdivision.Label;
    public string CountInLabel => string.Format(CultureInfo.CurrentCulture, CountInFormat, Playback.SelectedCountIn.Label);

    /// <summary>Every label the cycle buttons can show (#189): the buttons keep the width of the longest, so a click moves nothing.</summary>
    public IReadOnlyList<string> SubdivisionLabels => Playback.Subdivisions.Select(s => "♪ " + s.Label).ToList();

    public IReadOnlyList<string> CountInLabels =>
        Playback.CountIns.Select(c => string.Format(CultureInfo.CurrentCulture, CountInFormat, c.Label)).ToList();

    /// <summary>Opens a song at its start with its own tempo, in Practice.</summary>
    /// <param name="item">The library item it comes from; null for a song that is not stored (Perform grades are not kept).</param>
    public void Open(Song song, string title, LibraryItemType? type, PlayItem? item = null)
    {
        FlushSummary(); // #227: the run just played is stored with its own item
        EndWait(summary: false);
        Audio.Stop();
        Summary = null;
        _item = item;
        _practiceBpm = 0;
        _pass = new PassTracker(item?.PassRule ?? PassRule.Default); // another item: its own rule, counted from 0 (#53)
        _bestClean = item?.BestCleanBpm;
        IsPerform = false;
        if (!ReferenceEquals(song, Song))
            Feedback.ResetCommand.Execute(null); // another song: its own score
        Song = song;
        Timeline = new Timeline(song);
        SongTitle = title;
        ItemType = type;
        RefreshStrictness(); // the item's own strictness, also when the type stays (#52)
        OnPropertyChanged(nameof(GoalText));
        OnPropertyChanged(nameof(TempoProgress));
        OnPropertyChanged(nameof(PassStatusText));
        LoopSections = SectionsOf(song, Timeline);
        _barSections = BarSections(song, Timeline);
        Segments = SegmentsOf(_barSections);
        OnPropertyChanged(nameof(LoopSections));
        OnPropertyChanged(nameof(HasSections));
        OnPropertyChanged(nameof(Segments));
        OnPropertyChanged(nameof(ShowsTimeline));
        _lastLoop = null;
        Loop = null;
        // The trainer aims at the goal tempo, the one Perform plays at. An exercise practises with it at once (owner, #56): from 60 BPM
        // or one step above its best clean tempo; a song from 80 % of its tempo when the trainer is switched on.
        TrainerMode = TempoTrainerMode.Off;
        var goal = GoalTempo;
        (TrainerTargetBpm, TrainerStartBpm) = ((int)Math.Round(goal),
            IsTechnique ? TempoTrainer.ExerciseStart(_bestClean, goal, (int)Playback.TrainerStepBpm) : (int)Math.Round(goal * 0.8));
        OnPropertyChanged(nameof(TrainerMinBpm));
        OnPropertyChanged(nameof(TrainerMaxBpm));
        _startTick = 0;
        Bpm = IsTechnique ? (int)TrainerStartBpm : (int)Math.Round(song.InitialTempoBpm);
        if (IsTechnique)
            TrainerMode = TempoTrainerMode.Step;
        Audio.TempoFactor = 1;
        OnPropertyChanged(nameof(OriginalBpm));
        OnPropertyChanged(nameof(PercentText));
        UpdateFrame(new PlaybackPosition(0), playing: false);
    }

    /// <summary>The play view was opened: connect the kit for judging.</summary>
    public Task ConnectKitAsync() => Feedback.ConnectAsync();

    /// <summary>The song position the cursor shows now (heard position while playing, the start bar while stopped).</summary>
    public PlaybackPosition CursorPosition => IsWaiting ? new PlaybackPosition(WaitCursorTick())
        : Audio.IsPlaying && ReferenceEquals(Audio.Song, Song) ? Audio.HeardPosition() : new PlaybackPosition(_startTick);

    public double CursorTick => CursorPosition.Tick;

    /// <summary>Where the cursor's smoothing (#129) may look back to: the start of the run (stopped: the cursor itself, so it sits on its bar).</summary>
    public double SmoothFromTick => IsPlaying ? _runStartTick : CursorTick;

    // Playback lasts as long as the command runs; concurrent execution lets the same button stop it (#102).
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PlayStopAsync()
    {
        if (Song is not { } song)
            return;
        FlushSummary();
        if (IsPreparing)
        {
            CancelPreparing(); // #234: a second press does not start another run
            return;
        }
        if (IsWaiting)
        {
            EndWait(summary: true); // stopping a wait run shows what was played
            return;
        }
        if (IsPlaying && IsPerform)
        {
            Restart(); // the stop button in Perform: the run ends without a grade
            return;
        }
        if (IsPlaying)
        {
            // #152: a pause keeps the run and the bar; the next Play counts in again in front of it and goes on with the same run.
            _stoppedByUser = true;
            lock (_pauseSync)
                _pausing = true;
            _startTick = BarStart(Audio.HeardTick());
            Audio.Stop();
            return;
        }
        if (WaitMode && !IsPerform && Timeline is { } waitTimeline)
        {
            BeginWait(song, waitTimeline);
            return;
        }
        // #234: everything heard is ready before the run begins, so the time it takes is not part of it, and it can be cancelled with
        // nothing to undo (a paused run stays paused). What changes meanwhile (loop, tempo, mode) is read after it.
        Summary = null;
        if (_trainer is { } next && !IsPerform)
            Bpm = next.Bpm; // the trainer's tempo, where it stopped
        Audio.TempoFactor = Bpm / OriginalBpm;
        Audio.DrumsSilent = IsPerform; // Perform: you play the drums, so they are not waited for
        if (!await Audio.PrepareAsync(song))
        {
            if (!IsPreparing && !Audio.IsPlaying)
                Audio.DrumsSilent = false; // cancelled, or the output did not start (the card says why)
            return;
        }
        var resuming = IsPaused && !IsPerform && _runClock is not null;
        IsPaused = false;
        _stoppedByUser = false;
        _abandoned = false;
        Summary = null;
        var loop = _playingLoop = RangeOf(Loop) ?? ExerciseLoop() ?? PerformLoop();
        if (!resuming)
        {
            _loopRounds.Clear();
            LoopRoundText = loop is { Rounds: { } rounds } ? string.Format(CultureInfo.CurrentCulture, PerformRoundFormat, 1, rounds) : "";
        }
        if (IsPerform)
            _startTick = 0; // a Perform run is always the whole song
        else if (loop is not null)
            _startTick = loop.FromTick; // a loop starts at its first bar
        if (_trainer is { } trainer && !IsPerform)
            Bpm = trainer.Bpm; // the trainer's tempo, where it stopped
        Audio.TempoFactor = Bpm / OriginalBpm;
        var run = ++_run;
        System.Diagnostics.Stopwatch clock;
        if (resuming)
        {
            clock = _runClock!; // the same run goes on: its clock, its judgements (but not those of the bar played again)
            clock.Start();
            Feedback.ResumeRun(_startTick);
        }
        else
        {
            _runStartTick = _startTick;
            clock = System.Diagnostics.Stopwatch.StartNew(); // the duration shown in the summary and stored
            NewRun(clock);
            _runTempoChanged = false;
            _runPaused = false;
            Feedback.BeginRun();
            (_gapUsed, _gapSilent, _gapClicked) = (false, new JudgingTally(), new JudgingTally());
        }
        StartJudging(_startTick);
        Audio.DrumsSilent = IsPerform; // Perform: you play the drums
        StartGap();
        bool ended; // played to its end, by itself
        if (loop is { Seamless: false })
        {
            // A count-in before every round (#41): each round plays on its own, until stopped.
            ended = await Audio.PlayAsync(song, loop.FromTick, loop.UntilTick);
            while (ended && run == _run && !_stoppedByUser)
            {
                Feedback.FinishRound();
                StartJudging(loop.FromTick);
                ended = await Audio.PlayAsync(song, loop.FromTick, loop.UntilTick);
            }
        }
        else
            // A Perform run of rounds plays to the song's end after its last round (with the tail, so the last notes are judged).
            ended = await Audio.PlayAsync(song, _startTick, loop is { Rounds: not null } ? null : loop?.UntilTick, loop: loop is not null and not { Rounds: <= 1 });
        if (run != _run)
            return; // Play was pressed again meanwhile
        Audio.DrumsSilent = false;
        StopGap();
        Feedback.Stop();
        _playingLoop = null;
        bool paused;
        lock (_pauseSync) // Finish may come at the same moment (the hold's timer): it either finds the pause done or takes it over
        {
            paused = _pausing;
            if (paused)
            {
                // #152: paused, not finished: no summary yet (Finish, or holding Space, shows it).
                _pausing = false;
                clock.Stop();
                _runPaused = true;
                IsPaused = !_abandoned && Audio.Error is null;
            }
        }
        if (paused)
        {
            if (!IsPaused && !_abandoned)
                ShowSummary(clock.Elapsed);
            return;
        }
        // #53: a run played from bar 1 to the end at one tempo is a run of the pass rule (a loop counts its rounds instead).
        if (!IsTechnique && !_abandoned && !_stoppedByUser && !_runPaused && loop is null && _runStartTick == 0 && !_runTempoChanged && ended)
            CountPass(Feedback.RunTally);
        if (_abandoned)
            return;
        if (!ended) // stopped, or the output ended in the middle: not played to the end (#234)
        {
            ShowSummary(clock.Elapsed);
            return;
        }
        _startTick = loop?.FromTick ?? 0; // played to the end: the next Play starts over
        // #227: the summary (storing the run, rendering its worst bars) makes much garbage; it waits until the kit's last cymbal has
        // faded, so the collector's pauses of the audio thread are not heard. Whatever starts another run shows it first.
        var played = clock.Elapsed; // the run lasted until the song ended, not until the summary
        _pendingSummary = () => ShowSummary(played);
        await Audio.WhenQuietAsync(QuietBeforeSummary, LongestWaitForSummary);
        FlushSummary();
    }

    /// <summary>How long the output must have been quiet before the summary is made (#227).</summary>
    internal static readonly TimeSpan QuietBeforeSummary = TimeSpan.FromMilliseconds(150);

    /// <summary>The summary waits for quiet no longer than this (#227): the kit may go on ringing, or be played.</summary>
    internal static readonly TimeSpan LongestWaitForSummary = TimeSpan.FromSeconds(2.5);

    private Action? _pendingSummary;

    // Shows the summary of a run that ended and waits for quiet (#227), now: before another run starts, the song changes or the score
    // is reset, which would take its judgements.
    private void FlushSummary()
    {
        var pending = _pendingSummary;
        _pendingSummary = null;
        pending?.Invoke();
    }

    /// <summary>
    /// A Practice run is paused (#152): it keeps its judgements and its clock; Play goes on with it from the bar it paused in,
    /// Finish shows its summary.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFinish))]
    [NotifyPropertyChangedFor(nameof(ShowsPausedHint))]
    [NotifyCanExecuteChangedFor(nameof(FinishCommand))]
    private bool _isPaused;

    /// <summary>"Paused · Space goes on · hold Space to finish" above the notes (#152).</summary>
    public bool ShowsPausedHint => IsPaused && !IsHolding;

    /// <summary>"Keep holding Space to finish…" (#152).</summary>
    public bool ShowsFinishHold => IsHolding && !IsPerform;

    private bool _pausing; // the stop of the transport is a pause
    private readonly Lock _pauseSync = new(); // the end of a pause and Finish (#152)
    private bool _runPaused; // the run was paused at least once: it does not count for the pass rule (#53)

    /// <summary>The Finish button: a Practice run is going or paused.</summary>
    public bool CanFinish => IsPaused || _pausing || (IsPlaying && !IsPerform);

    /// <summary>The play button pauses a Practice run (#152); it stops a Perform or wait mode run.</summary>
    public bool ShowsPause => IsPlaying && !IsPerform && !IsWaiting;

    public bool ShowsStop => IsPlaying && !ShowsPause || IsPreparing;

    public bool ShowsPlay => !IsPlaying && !IsPreparing;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsPlaying) or nameof(IsPerform))
        {
            OnPropertyChanged(nameof(CanFinish));
            OnPropertyChanged(nameof(ShowsPause));
            OnPropertyChanged(nameof(ShowsStop));
            OnPropertyChanged(nameof(ShowsPlay));
            FinishCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Ends the run and shows its summary (#152): the Finish button, or Space held for <see cref="StopHold"/>.</summary>
    [RelayCommand(CanExecute = nameof(CanFinish))]
    private void Finish()
    {
        lock (_pauseSync)
            FinishLocked();
    }

    private void FinishLocked()
    {
        if (IsWaiting)
            EndWait(summary: true);
        else if (IsPaused)
        {
            IsPaused = false;
            ShowSummary(_runClock?.Elapsed ?? TimeSpan.Zero);
        }
        else if (_pausing)
            _pausing = false; // the transport is still stopping for a pause: it becomes the end of the run (its summary follows)
        else if (IsPlaying && !IsPerform)
        {
            _stoppedByUser = true; // a stop, not a pause: the summary follows when the transport has stopped
            _startTick = BarStart(Audio.HeardTick());
            Audio.Stop();
        }
    }

    // A paused run that is left (Esc, Home, closing, a loop, mode or wait mode change) is stored without a summary.
    private void EndPause()
    {
        if (!IsPaused)
            return;
        IsPaused = false;
        StoreRun(_runClock?.Elapsed ?? TimeSpan.Zero, null);
    }

    [RelayCommand]
    private void Restart()
    {
        FlushSummary();
        CancelPreparing();
        EndWait(summary: false);
        EndPause();
        if (Audio.IsPlaying)
        {
            _stoppedByUser = true;
            _abandoned = true;
            StoreRun(_runClock?.Elapsed ?? TimeSpan.Zero, null); // Esc, Home, closing: no summary, but the time played counts
            Audio.Stop();
        }
        _startTick = 0;
    }

    // A run with hits ends: it is stored with its hits (#57), and with the score on it gets its summary and counts for "today on this item".
    private void ShowSummary(TimeSpan duration)
    {
        var tally = Feedback.RunTally;
        if (tally.Played == 0)
            return; // nothing was played (no kit, or just listening)
        var dynamics = Dynamics.Summarize(Dynamics.Judge(Feedback.RunJudgements));
        // #51: the grade from timing, dynamics, consistency and ornaments; the library keeps the best one with its overall score.
        var perform = IsPerform ? PerformGrades.Result(tally, dynamics) : null;
        StoreRun(duration, perform);
        if (!ShowsScore)
            return; // #46: feedback only, no summary (the time and the hits are stored all the same)
        var today = Today(); // counted when the run was stored
        var type = new LibraryItemTypeText(HasType ? TypeText : "", IsTechnique);
        if (perform is not null && _item is { } item && RecordPerform is { } record)
            _ = record(item.Id, perform.Grade, perform.Overall);
        var summary = new RunSummaryViewModel(tally, today, Feedback.Settings, DifficultyText, SongTitle, type, Bpm, duration, Retry, () => Summary = null, Close, perform,
            dynamics)
        {
            LoopsText = RunSummaryViewModel.Loops(_loopRounds, CleanPerfectShare),
            Pass = null, // no pass criteria in the summary (owner, #56): Practice shows the tempo progress, Perform the grade
            GapText = _gapUsed && !IsWaiting ? string.Format(CultureInfo.CurrentCulture, SummaryGapFormat, Drift(_gapClicked), Drift(_gapSilent)) : "",
        };
        summary.PractiseBar = PractiseBar; // #59
        if (Song is { } played) // #58: drift, insights, worst bars, filled before the view shows the summary
            summary.WithDetail(new RunDetail(Feedback.RunJudgements.ToList(), Feedback.RunPlaces.ToList(), played,
                Feedback.Notes.ToDictionary(n => n.Key, n => n.Value), dynamics));
        Summary = summary;
        // #113: after the run is stored, its last runs on this preset may suggest another one.
        if (!IsPerform && _item is { } current && LoadRuns is { } load)
            _ = SuggestPresetAsync(summary, current.Id, load);
    }

    /// <summary>The stored runs of a library item (#113); set by the main window.</summary>
    public Func<int, Task<IReadOnlyList<PracticeRun>>>? LoadRuns { get; set; }

    private Task _storing = Task.CompletedTask;

    private async Task SuggestPresetAsync(RunSummaryViewModel summary, int itemId, Func<int, Task<IReadOnlyList<PracticeRun>>> load)
    {
        try
        {
            await _storing;
            var runs = await load(itemId);
            var passNotes = Timeline?.Notes().Count() ?? 1;
            if (PresetSuggestion.For(runs, Difficulty.Difficulty, Difficulty.LabelOf, GoalTempo, passNotes) is { } suggestion && ReferenceEquals(Summary, summary))
            {
                summary.ApplySuggestion = s => Difficulty.Difficulty = s.To;
                summary.Suggestion = suggestion;
            }
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.TraceWarning("No preset suggestion: " + e.Message); // only a hint; the summary stays
        }
    }

    /// <summary>
    /// "Practise worst bars" (#59): loops a written bar at a slower tempo (<see cref="WorstBarBpm"/>) and starts at once. A Perform run
    /// goes back to Practice; the tempo trainer is switched off, so the slower tempo stays.
    /// </summary>
    public void PractiseBar(int writtenBar)
    {
        var bpm = WorstBarBpm(Bpm);
        Summary = null;
        if (IsPerform)
            SetMode(false);
        if (IsTrainerOn)
            TrainerMode = TempoTrainerMode.Off;
        LoopWrittenBars(writtenBar, writtenBar);
        Bpm = bpm;
        if (!IsPlaying)
            PlayStopCommand.Execute(null);
    }

    /// <summary>The tempo a bar is practised at from the summary: ⅞ of the run's tempo to the nearest 5 BPM (80 → 70, mockup 04).</summary>
    public static int WorstBarBpm(int bpm) => Math.Clamp((int)(Math.Round(bpm * 0.875 / 5) * 5), MinBpm, Math.Max(MinBpm, bpm));

    /// <summary>Stores a run with its hits (#57); set by the main window.</summary>
    public Func<RunRecord, Task>? RecordRun { get; set; }

    private System.Diagnostics.Stopwatch? _runClock;
    private DateTimeOffset _runStartedAt;
    private int _runId;
    private int _storedRunId = -1;

    // A run (transport or wait mode) starts: its clock, and it can be stored once.
    private void NewRun(System.Diagnostics.Stopwatch clock)
    {
        _runId++;
        _runClock = clock;
        _runStartedAt = DateTimeOffset.Now;
    }

    /// <summary>
    /// Stores the run that is ending with its hits and the time played (#57): once per run, however it ends: played to the end,
    /// stopped, left with Esc or Home, a loop or mode change, Perform without a grade, the score hidden. A run without a hit is not
    /// stored (just listening).
    /// </summary>
    private void StoreRun(TimeSpan duration, PerformResult? perform)
    {
        if (_storedRunId == _runId || _runClock is null || Feedback.RunTally.Played == 0)
            return;
        _storedRunId = _runId;
        _storing = RecordRun?.Invoke(RunRecordOf(duration, perform)) ?? Task.CompletedTask;
        // "Today on this item": every stored run counts, also one left with Esc or not finished (owner feedback).
        var today = Today();
        today.Runs++;
        foreach (var j in Feedback.RunJudgements)
            today.Total.Add(j);
        if (Feedback.RunTally.Accuracy is { } accuracy)
            today.BestAccuracy = Math.Max(today.BestAccuracy ?? 0, accuracy);
    }

    // The runs of today on the item played (kept while the app runs).
    private DayTally Today()
    {
        var key = (DateOnly.FromDateTime(DateTime.Now), SongTitle);
        if (!_today.TryGetValue(key, out var today))
            _today[key] = today = new DayTally();
        return today;
    }

    /// <summary>
    /// The run being played, for the practice time shown live (#61 feedback): when it started and its library item; null while
    /// nothing plays or nothing was hit yet (just listening).
    /// </summary>
    public (DateTimeOffset StartedAt, int? ItemId)? LiveRun =>
        (IsPlaying || IsWaiting) && _runClock is not null && _storedRunId != _runId && Feedback.RunTally.Played > 0
            ? (_runStartedAt, _item?.Id)
            : null;

    // What the history keeps of a run: when, how (mode, tempo, preset, the settings as JSON) and every judged note and wrong hit.
    private RunRecord RunRecordOf(TimeSpan duration, PerformResult? perform)
    {
        var ended = DateTimeOffset.Now;
        var mode = IsPerform ? RunMode.Perform : WaitMode ? RunMode.Wait : RunMode.Practice;
        var settings = Feedback.Settings;
        var snapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            settings.PerfectMs,
            settings.HitMs,
            settings.MissedBeyondMs,
            Strictness = settings.Strictness.ToString(),
            Loop = Loop is { } loop ? new { loop.FirstBar, loop.LastBar, loop.Section } : null,
            TempoTrainer = _trainer is { } trainer && !IsPerform
                ? new { Mode = trainer.Settings.Mode.ToString(), trainer.Settings.StartBpm, trainer.Settings.TargetBpm, trainer.Settings.StepBpm }
                : null,
            GapClick = IsGapOn && !IsPerform,
            Metronome = MetronomeOn,
        });
        var places = Feedback.RunPlaces;
        var hits = Feedback.RunJudgements.Select((j, i) => new HitRecord(j.Rating, j.Reason, places[i].Tick, places[i].Bar, j.Note?.Instrument,
            j.Hit?.Instrument, j.Hit?.Zone ?? Zone.Default, j.Hit?.MidiNote, j.Hit?.Velocity,
            j.Hit is { Instrument: DrumInstrument.HiHat } hihat ? (hihat.Articulation & Articulation.Open) != 0 : null, j.Hit?.TimeMs, j.OffsetMs)).ToList();
        var fromBar = Timeline?.Measures.LastOrDefault(m => m.StartTick <= _runStartTick)?.WrittenIndex ?? 0;
        return new RunRecord(_item?.Id, SongTitle, ended - duration, ended, mode, Bpm, DifficultyText, settings.Strictness, fromBar, !_stoppedByUser,
            snapshot, RunMetrics.From(Feedback.RunTally), hits) { Grade = perform?.Grade, Overall = perform?.Overall };
    }

    /// <summary>Plays the last run again from where it started.</summary>
    private void Retry()
    {
        Summary = null;
        _startTick = _runStartTick;
        PlayStopCommand.Execute(null);
    }

    [RelayCommand]
    private void TempoUp() => ChangeTempo(1);

    [RelayCommand]
    private void TempoDown() => ChangeTempo(-1);

    public void ChangeTempo(int delta)
    {
        if (!IsPerform)
            Bpm = Math.Clamp(Bpm + delta, MinBpm, MaxBpm);
    }

    [RelayCommand]
    private void CycleSubdivision()
    {
        var all = Playback.Subdivisions;
        Playback.SelectedSubdivision = all[(all.ToList().IndexOf(Playback.SelectedSubdivision) + 1) % all.Count];
    }

    [RelayCommand]
    private void CycleCountIn()
    {
        var all = Playback.CountIns;
        Playback.SelectedCountIn = all[(all.ToList().IndexOf(Playback.SelectedCountIn) + 1) % all.Count];
    }

    [RelayCommand]
    private void Close()
    {
        Restart();
        _close();
    }

    private void StopOrBack()
    {
        if (IsPreparing)
            CancelPreparing(); // #234: only the preparation; the view stays
        else if (IsPlaying)
            Restart();
        else
            Close();
    }

    /// <summary>Previous / next bar: jumps while playing, moves the start bar while stopped.</summary>
    private void MoveBar(int delta)
    {
        if (IsPerform || Timeline is not { Measures.Count: > 0 } timeline)
            return; // a Perform run does not jump
        var current = NotationCursor.PlayedAt(timeline, Math.Max(0, NowTick()));
        var (first, last) = IsPlaying && Loop is { } loop ? (loop.FirstBar, loop.LastBar) : (0, timeline.Measures.Count - 1); // a playing loop keeps to its bars
        GoTo(timeline.Measures[Math.Clamp(current + delta, first, last)].StartTick);
    }

    /// <summary>
    /// A click on a bar of the notes (#153), like ← / →: jumps there while playing, moves the start bar while stopped or paused. A
    /// written bar played more than once (repeats) is the time nearest the cursor; a playing loop keeps to its bars. Not in Perform.
    /// </summary>
    public void JumpToWrittenBar(int written)
    {
        if (IsPerform || Timeline is not { Measures.Count: > 0 } timeline)
            return;
        var current = NotationCursor.PlayedAt(timeline, Math.Max(0, NowTick()));
        var (first, last) = IsPlaying && Loop is { } loop ? (loop.FirstBar, loop.LastBar) : (0, timeline.Measures.Count - 1);
        var played = Enumerable.Range(first, last - first + 1).Where(i => timeline.Measures[i].WrittenIndex == written)
            .OrderBy(i => Math.Abs(i - current)).Cast<int?>().FirstOrDefault();
        if (played is { } index)
            GoTo(timeline.Measures[index].StartTick);
    }

    private void GoTo(long target)
    {
        if (IsWaiting && Song is { } song && Timeline is { } timeline)
            StartWaitRound(song, timeline, target); // waits at the first chord from there
        else if (IsPlaying)
        {
            Audio.Seek(target);
            if (Feedback.IsActive)
                StartJudging(target);
        }
        else
            _startTick = target;
    }

    private void StartJudging(long fromTick, bool resume = false)
    {
        if (Song is { } song && Timeline is { } timeline)
            Feedback.Start(song, timeline, Math.Abs(Audio.TempoFactor - 1) < 1e-9 ? timeline.TempoMap : timeline.TempoMap.Scaled(Audio.TempoFactor), fromTick, _playingLoop, resume);
    }

    // Where judging goes on after a change: the heard position, or the start of the round being prepared (#234).
    private long JudgeFrom() => Audio.IsPlaying ? (long)Math.Ceiling(Audio.HeardTick()) : _playingLoop?.FromTick ?? _startTick;

    private long BarStart(double tick) =>
        Timeline is { Measures.Count: > 0 } timeline ? timeline.Measures[NotationCursor.PlayedAt(timeline, Math.Max(0, tick))].StartTick : 0;

    /// <summary>Called by the view every frame with the cursor's position: updates the bar/beat display and the beat light.</summary>
    public void UpdateFrame(PlaybackPosition position, bool playing)
    {
        var tick = position.Tick;
        if (Song is not { } song || Timeline is not { Measures.Count: > 0 } timeline)
            return;
        var played = NotationCursor.PlayedAt(timeline, Math.Max(0, tick));
        var pm = timeline.Measures[played];
        var signature = song.Measures[pm.WrittenIndex].TimeSignature;
        string text;
        double phase;
        int beat;
        if (position.IsCountingIn)
        {
            // Count-in (#103): the cursor waits on the start bar, the display counts the beats.
            beat = position.CountInBeat - 1;
            phase = position.CountInPhase;
            text = string.Format(CultureInfo.CurrentCulture, CountInPositionFormat, position.CountInBeat);
        }
        else
        {
            var offset = tick - pm.StartTick;
            beat = Math.Min((int)(offset / signature.TicksPerBeat), signature.Numerator - 1); // the tail after the last bar stays on its last beat
            phase = offset / signature.TicksPerBeat - beat;
            text = string.Format(CultureInfo.CurrentCulture, PositionFormat, played + 1, beat + 1);
            if (playing && Audio.IsPlaying)
                GapBarEntered(played, tick);
            UpdateSections(played);
        }
        if (playing)
            Feedback.Update();
        PositionText = text;
        Pulse = !playing || IsWaiting || phase > 0.18 ? BeatPulse.None : beat == 0 ? BeatPulse.Accent : BeatPulse.Beat;
    }
}
