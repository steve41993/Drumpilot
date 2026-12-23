using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Controls;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;
using Drumpilot.Data;
using Drumpilot.Notation;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// Step-grid editor (#13, mockup 10): one bar at a time in the grid, the whole song as a notation strip with the bar highlighted.
/// Note types and sticking (#14) and time signature, grid, tempo and sections (#15) come next; their controls are already
/// in place but disabled.
/// </summary>
public sealed partial class EditorPageViewModel : PageViewModel
{
    public const double MinZoom = 0.6;
    public const double MaxZoom = 2.5;
    public const double ZoomStep = 0.1;

    private static readonly CompositeFormat ComingWithFormat = CompositeFormat.Parse(Strings.ComingWithIssue);
    private static readonly CompositeFormat SelectedBeatFormat = CompositeFormat.Parse(Strings.EditorSelectedBeat);
    private static readonly CompositeFormat SelectedStepFormat = CompositeFormat.Parse(Strings.EditorSelectedStep);

    private readonly SongEditor _editor = new(SampleSongs.RockGrooveWithFill());
    private Measure? _clipboard;
    private IDisposable? _stroke;
    private bool _strokeSets;
    private IReadOnlyList<DrumInstrument> _rows = [];

    private static readonly CompositeFormat UnsavedFormat = CompositeFormat.Parse(Strings.DialogUnsavedMessage);

    private readonly LibraryService _library;
    private readonly IDialogs _dialogs;

    public EditorPageViewModel(CommandRegistry commands, NotationPreferences notation, LibraryService library, IDialogs dialogs,
        AudioService? audio = null, Action<Song, string, LibraryItemType?>? practise = null)
        : base(Strings.NavEditor, CommandScope.Editor)
    {
        Notation = notation;
        Audio = audio;
        _practise = practise;
        _library = library;
        _dialogs = dialogs;
        _library.WhenChanged(RefreshItemTypeAsync);
        _editor.Changed += (_, _) => Refresh();
        // Edits while it plays are heard at once (#23), e.g. changing a looped bar. Moving the cursor or the bar (also when the
        // editor follows the playing bar) is no edit: reloading then re-rendered the drums and glitched at every bar line.
        _editor.Changed += (_, _) =>
        {
            if (IsPlaying && !ReferenceEquals(_editor.Song, _playedFrom))
                Audio!.SongChanged(SongToPlay(_editor.Song)); // #158: with the recording, as it plays with it
        };
        if (audio is not null)
            audio.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AudioService.IsPlaying))
                {
                    OnPropertyChanged(nameof(IsPlaying));
                    if (!audio.IsPlaying)
                        PlayStep = -1;
                }
                if (e.PropertyName == nameof(AudioService.IsLooping))
                    IsLooping = audio.IsLooping;
            };

        void Editor(string id, string title, string[] gestures, Action action, bool allowInTextInput = true) =>
            commands.Register($"editor.{id}", title, gestures, CommandScope.Editor, action, allowInTextInput);

        Editor("cursorLeft", Strings.CommandCursorLeft, ["Left"], () => MoveCursor(0, -1));
        Editor("cursorRight", Strings.CommandCursorRight, ["Right"], () => MoveCursor(0, 1));
        Editor("cursorUp", Strings.CommandCursorUp, ["Up"], () => MoveCursor(-1, 0));
        Editor("cursorDown", Strings.CommandCursorDown, ["Down"], () => MoveCursor(1, 0));
        Editor("cursorFirstStep", Strings.CommandCursorFirstStep, ["Home"], () => SetCursor(CursorRow, 0));
        Editor("cursorLastStep", Strings.CommandCursorLastStep, ["End"], () => SetCursor(CursorRow, StepCount - 1));
        // Enter: with a brush it applies the brush like a click, without one it toggles a plain note (#100, #23: Space went to playback).
        Editor("toggleNote", Strings.CommandToggleNote, ["Enter"], () => { if (Brush is null) ToggleAtCursor(); else ApplyBrushAtCursor(); });
        Editor("clearNote", Strings.CommandClearNote, ["Delete", "Back"], () => SetAtCursor(false));
        Editor("undo", Strings.CommandUndo, ["Ctrl+Z"], Undo, allowInTextInput: false);
        Editor("redo", Strings.CommandRedo, ["Ctrl+Y", "Ctrl+Shift+Z"], Redo, allowInTextInput: false);
        Editor("previousBar", Strings.CommandPreviousBar, ["PageUp"], PreviousBar);
        Editor("nextBar", Strings.CommandNextBar, ["PageDown"], NextBar);
        Editor("addBar", Strings.CommandAddBar, ["Insert"], AddBar);
        Editor("duplicateBar", Strings.CommandDuplicateBar, ["Ctrl+D"], DuplicateBar);
        Editor("deleteBar", Strings.CommandDeleteBar, ["Ctrl+Delete"], DeleteBar, allowInTextInput: false);
        Editor("copyBar", Strings.CommandCopyBar, ["Ctrl+C"], () => _clipboard = SongEditor.Content(_editor.Measure), allowInTextInput: false);
        Editor("pasteBar", Strings.CommandPasteBar, ["Ctrl+V"], PasteBar, allowInTextInput: false);
        Editor("save", Strings.CommandSave, ["Ctrl+S"], () => SaveCommand.Execute(null));
        Editor("zoomIn",Strings.CommandZoomIn, ["Ctrl+OemPlus", "Ctrl+Shift+OemPlus", "Ctrl+Add"], () => Zoom += ZoomStep);
        Editor("zoomOut", Strings.CommandZoomOut, ["Ctrl+OemMinus", "Ctrl+Subtract"], () => Zoom -= ZoomStep);
        Editor("zoomReset", Strings.CommandZoomReset, ["Ctrl+D0", "Ctrl+NumPad0"], () => Zoom = 1.0);

        // Note types (#14, #99, #100): a key switches the brush (Clear types too); it does not change notes.
        NoteTypes = NoteTypeOptions.All.Select(o => new NoteTypeOption(o.Type, o.Symbol, o.Label,
            commands.Register($"editor.type.{o.Id}", o.Label, [o.Gesture], CommandScope.Editor, () => ToggleBrush(o.Type)))).ToList();
        Editor("brushOff", Strings.CommandBrushOff, ["Escape"], () => Brush = null);
        Editor("playBar", Strings.CommandPlayBar, ["Space"], () => PlayBarCommand.Execute(null));
        Editor("playAll", Strings.CommandPlayFromBar, ["Shift+Space"], () => PlayFromBarCommand.Execute(null));
        Editor("playSong", Strings.CommandPlaySong, ["Ctrl+Space"], () => PlaySongCommand.Execute(null));
        Editor("practise", Strings.CommandPractiseExercise, ["Ctrl+P"], () => PractiseCommand.Execute(null), allowInTextInput: false);
        Editor("loop", Strings.CommandLoop, ["L"], ToggleLoop);
        Editor("stickingRight", Strings.CommandStickingRight, ["Shift+R"], () => ToggleSticking(Sticking.Right));
        Editor("stickingLeft", Strings.CommandStickingLeft, ["Shift+L"], () => ToggleSticking(Sticking.Left));
        Editor("stickingAuto", Strings.CommandStickingAuto, ["Shift+A"], () => _editor.AutoSticking());
        Editor("stickingClear", Strings.CommandStickingClear, ["Shift+C"], () => _editor.ClearSticking());
        Editor("toggleTriplet", Strings.CommandToggleTriplet, ["T"], () => ToggleTripletBeat(_steps[CursorStep].Beat));
        KitInputTip = commands.Register("editor.kitInput", Strings.CommandKitInput, ["Ctrl+Shift+K"], CommandScope.Editor, ToggleKitInput).TitleWithGesture;
        RecordTip = commands.Register("editor.record", Strings.CommandRecord, ["Ctrl+R"], CommandScope.Editor, () => RecordCommand.Execute(null), allowInTextInput: false).TitleWithGesture; // #72
        BackingSwitchTip = commands.Register("editor.backingPart", Strings.CommandBackingPart, ["Ctrl+B"], CommandScope.Editor, CycleBackingPart).TitleWithGesture; // #158

        string Tip(string id) => commands.Get($"editor.{id}").TitleWithGesture;
        PlayBarTip = Tip("playBar") + " · " + Tip("playAll") + " · " + Tip("playSong");
        PlayModes =
        [
            new(EditorPlayMode.Bar, Strings.EditorPlayBar, commands.Get("editor.playBar").GestureText),
            new(EditorPlayMode.FromBar, Strings.EditorPlayFromBar, commands.Get("editor.playAll").GestureText),
            new(EditorPlayMode.Song, Strings.EditorPlaySong, commands.Get("editor.playSong").GestureText),
        ];
        LoopTip = Tip("loop");
        PractiseTip = Tip("practise");
        UndoTip = Tip("undo");
        RedoTip = Tip("redo");
        PreviousBarTip = Tip("previousBar");
        NextBarTip = Tip("nextBar");
        AddBarTip = Tip("addBar");
        DuplicateBarTip = Tip("duplicateBar");
        DeleteBarTip = Tip("deleteBar");
        SaveTip = Tip("save");
        StickingRightTip = Tip("stickingRight");
        StickingLeftTip = Tip("stickingLeft");
        StickingAutoTip = Tip("stickingAuto");
        StickingClearTip = Tip("stickingClear");
        Refresh();
    }

    public NotationPreferences Notation { get; }

    public string UndoTip { get; }
    public string RedoTip { get; }
    public string PreviousBarTip { get; }
    public string NextBarTip { get; }
    public string AddBarTip { get; }
    public string DuplicateBarTip { get; }
    public string DeleteBarTip { get; }
    public string StickingRightTip { get; }
    public string StickingLeftTip { get; }
    public string StickingAutoTip { get; }
    public string StickingClearTip { get; }

    /// <summary>The note-type palette in mockup order.</summary>
    public IReadOnlyList<NoteTypeOption> NoteTypes { get; }

    /// <summary>Disabled controls of later issues name the issue in their tooltip (vision.md: the mockups are the spec).</summary>
    public static string ComingWith(int issue) => string.Format(CultureInfo.CurrentCulture, ComingWithFormat, issue);

    public string PlayBarTip { get; private set; } = "";
    public string LoopTip { get; private set; } = "";
    public string PractiseTip { get; private set; } = "";

    private readonly Action<Song, string, LibraryItemType?>? _practise;

    /// <summary>Ctrl+P: the edited exercise (saved or not) in the play view, to practise it with the cursor (#106).</summary>
    [RelayCommand]
    private void Practise()
    {
        Audio?.Stop();
        _practise?.Invoke(Song, SongTitle, ItemType);
    }

    /// <summary>Ctrl+Space: the whole exercise from the start, the editor following the bars (#106).</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlaySong() => Play(EditorPlayMode.Song);

    /// <summary>Playback from the editor (#23); null in tests without audio.</summary>
    public AudioService? Audio { get; }

    // Playback started here (not the play view); the song object changes with every edit, so it is not compared.
    private bool _playingHere;
    private int _playRun; // the run that set _playingHere: a stopped run ending late must not clear the flag of the next one (#125)

    public bool IsPlaying => _playingHere && Audio is { IsPlaying: true };

    /// <summary>The played bar (or the exercise from the bar) repeats until stopped; switching it while playing applies at once.</summary>
    [ObservableProperty]
    private bool _isLooping;

    partial void OnIsLoopingChanged(bool value)
    {
        if (Audio is not null)
            Audio.IsLooping = value;
    }

    /// <summary>The step of this bar that sounds now, -1 otherwise (the grid highlights it).</summary>
    [ObservableProperty]
    private int _playStep = -1;

    private bool _followBars; // playing from the bar to the end: the editor shows the bar that plays

    [RelayCommand]
    private void ToggleLoop() => IsLooping = !IsLooping;

    /// <summary>Space: plays the current bar with count-in (looped with L), or stops.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayBar() => Play(EditorPlayMode.Bar);

    /// <summary>Shift+Space: plays from the current bar to the end of the exercise (looped with L), or stops.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayFromBar() => Play(EditorPlayMode.FromBar);

    /// <summary>The Play button (#112): plays the chosen mode, or stops.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Play() => Play(PlayMode);

    /// <summary>What the Play button plays; the play shortcuts set it too, so it shows the last used mode (#112).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayModeLabel))]
    private EditorPlayMode _playMode;

    public string PlayModeLabel => PlayModes.First(m => m.Mode == PlayMode).Label;

    /// <summary>The entries of the Play button's menu, with their shortcuts.</summary>
    public IReadOnlyList<PlayModeOption> PlayModes { get; private set; } = [];

    [RelayCommand]
    private void SelectPlayMode(EditorPlayMode mode) => PlayMode = mode;

    private Task Play(EditorPlayMode mode)
    {
        if (!IsPlaying)
            PlayMode = mode;
        return mode switch
        {
            EditorPlayMode.Bar => PlayAsync(wholeRest: false),
            EditorPlayMode.FromBar => PlayAsync(wholeRest: true),
            _ => PlayAsync(wholeRest: true, fromStart: true),
        };
    }

    private async Task PlayAsync(bool wholeRest, bool fromStart = false)
    {
        if (Audio is null)
            return;
        if (IsPlaying || Audio.IsPreparing) // #234: a second press cancels what Play waits for
        {
            if (IsRecording)
                StopRecording(); // #72: the take ends where it is
            else
                Audio.Stop();
            return;
        }
        // The first time the bar is played in the play order (repeats resolved). #158: with a recording the song plays as it does with
        // it, behind its drumless intro; the song still starts at its own first bar.
        var song = SongToPlay(Song);
        var timeline = new Timeline(song);
        var written = (fromStart ? 0 : MeasureIndex) + _introBars;
        if (timeline.Measures.FirstOrDefault(m => m.WrittenIndex == written) is not { } bar)
            return;
        _followBars = wholeRest;
        _playingHere = true;
        var run = ++_playRun;
        Audio.TempoFactor = 1;
        try
        {
            await Audio.PlayAsync(song, bar.StartTick, wholeRest ? null : bar.StartTick + _editor.Measure.Length, IsLooping);
        }
        finally
        {
            // Stop and Play again quickly: this run may end after the next one started (a busy machine), which keeps its flags.
            if (run == _playRun)
            {
                _playingHere = false;
                _followBars = false;
                OnPropertyChanged(nameof(IsPlaying));
            }
        }
        if (run == _playRun)
            PlayStep = -1;
    }

    /// <summary>Called by the view every frame while playing: highlights the sounding step and follows the bar.</summary>
    public void UpdatePlayback()
    {
        if (!IsPlaying || Audio!.Timeline is not { Measures.Count: > 0 } timeline)
        {
            PlayStep = -1;
            return;
        }
        var position = Audio.HeardPosition();
        if (position.IsCountingIn)
        {
            PlayStep = -1; // counting in
            return;
        }
        var tick = position.Tick;
        HeardWhileRecording(tick); // #72
        var played = timeline.Measures[Drumpilot.Notation.NotationCursor.PlayedAt(timeline, tick)];
        var writtenIndex = played.WrittenIndex - _introBars; // #158: the drumless intro is not in the editor
        if (writtenIndex < 0)
        {
            PlayStep = -1;
            return;
        }
        if (writtenIndex != MeasureIndex && _followBars)
            _editor.GoTo(writtenIndex);
        if (writtenIndex != MeasureIndex)
        {
            PlayStep = -1;
            return;
        }
        var offset = tick - played.StartTick;
        PlayStep = _steps.ToList().FindLastIndex(s => s.Offset <= offset);
    }
    public string SaveTip { get; }

    /// <summary>
    /// The brush (#99): the type a left click puts on notes, highlighted in the palette; null = no brush, a click only adds plain
    /// notes or selects. Keys and the palette only switch the brush, they never change notes.
    /// </summary>
    [ObservableProperty]
    private NoteType? _brush;

    /// <summary>Sticking of the note at the cursor; null for an empty cell.</summary>
    [ObservableProperty]
    private Sticking? _cursorSticking;

    [ObservableProperty]
    private Song _song = null!;

    [ObservableProperty]
    private StepGridModel? _grid;

    [ObservableProperty]
    private int _measureIndex;

    [ObservableProperty]
    private string _barText = "";

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private bool _canUndo;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RedoCommand))]
    private bool _canRedo;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousBarCommand))]
    private bool _canGoBack;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextBarCommand))]
    private bool _canGoForward;

    [ObservableProperty]
    private string _selectionText = "";

    [ObservableProperty]
    private string _selectionDetail = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomPercent))]
    private double _zoom = 1.0;

    public string ZoomPercent => $"{Zoom * 100:0} %";

    // The cursor follows its instrument and its position in the bar, so it stays put when rows appear (e.g. a splash is
    // added) or a beat switches between straight and triplets.
    private DrumInstrument _cursorInstrument = DrumInstrument.Snare;
    private long _cursorOffset;
    private IReadOnlyList<GridStep> _steps = [];

    // Beats switched against the grid default, per bar index; a session setting, the notes themselves decide on reload (#15).
    private readonly Dictionary<int, HashSet<int>> _toggledBeats = [];
    private bool _refreshing;

    private KitVoicesViewModel? _voices;

    /// <summary>The kit's optional voices (#119): extra grid rows, chosen in the Voices menu (shared with the mapping).</summary>
    public KitVoicesViewModel? Voices
    {
        get => _voices;
        set
        {
            _voices = value;
            if (value is not null)
                value.Changed += Refresh;
            OnPropertyChanged();
            Refresh();
        }
    }

    public int CursorRow { get; private set; }
    public int CursorStep { get; private set; }

    private int StepCount => _steps.Count;

    /// <summary>Default division of every beat (Grid selector of mockup 10).</summary>
    [ObservableProperty]
    private GridResolution _resolution = GridResolution.Sixteenth;

    partial void OnResolutionChanged(GridResolution value)
    {
        _toggledBeats.Clear();
        Refresh();
    }

    [RelayCommand]
    private void SetResolution(GridResolution resolution) => Resolution = resolution;

    /// <summary>Triplets as the default of every beat, independent of the resolution (#97).</summary>
    [ObservableProperty]
    private bool _triplets;

    partial void OnTripletsChanged(bool value)
    {
        _toggledBeats.Clear();
        Refresh();
    }

    [RelayCommand]
    private void ToggleTriplets() => Triplets = !Triplets;

    /// <summary>Switches a beat of the current bar between straight and triplets.</summary>
    public void ToggleTripletBeat(int beat)
    {
        if (!_toggledBeats.TryGetValue(MeasureIndex, out var beats))
            _toggledBeats[MeasureIndex] = beats = [];
        if (!beats.Remove(beat))
            beats.Add(beat);
        Refresh();
    }

    /// <summary>Choices of the two time-signature boxes, as in TuxGuitar (owner decision #96).</summary>
    public IReadOnlyList<int> Numerators { get; } = Enumerable.Range(1, 32).ToList();
    public IReadOnlyList<int> Denominators { get; } = [1, 2, 4, 8, 16, 32];

    /// <summary>The current bar's time signature; a change applies to the following bars up to the next change.</summary>
    public int TimeSignatureNumerator
    {
        get => _editor.Measure.TimeSignature.Numerator;
        set
        {
            if (!_refreshing && value >= 1)
                _editor.SetTimeSignature(new TimeSignature(value, _editor.Measure.TimeSignature.Denominator));
        }
    }

    public int TimeSignatureDenominator
    {
        get => _editor.Measure.TimeSignature.Denominator;
        set
        {
            if (!_refreshing && Denominators.Contains(value))
                _editor.SetTimeSignature(new TimeSignature(_editor.Measure.TimeSignature.Numerator, value));
        }
    }

    /// <summary>Tempo at the start of the bar, as typed in the field (committed on focus loss).</summary>
    public string TempoInput
    {
        get => _editor.TempoAtStart(MeasureIndex).ToString("0.#", CultureInfo.CurrentCulture);
        set
        {
            if (double.TryParse(value?.Replace("BPM", "", StringComparison.OrdinalIgnoreCase).Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var bpm))
                _editor.SetTempo(Math.Round(bpm, 1));
            OnPropertyChanged(); // show the stored value again, e.g. after invalid input
        }
    }

    /// <summary>Section names of the song plus "—" (no section), for the section field.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _sectionNames = [];

    /// <summary>The section of the current bar; choosing or typing a name lets a section start at this bar.</summary>
    public string SectionInput
    {
        // Empty when the bar has no section, so the box shows its "new section" placeholder (#96).
        get => _editor.SectionAt(MeasureIndex) ?? "";
        set
        {
            if (!_refreshing && value is not null)
                _editor.SetSection(value == NoSection ? null : value);
        }
    }

    private const string NoSection = "—";

    public string BpmGoalTip { get; } = ComingWith(52);
    public string GridTip { get; } = Strings.EditorGridTip;
    public string TripletsTip { get; } = Strings.EditorTripletsTip;

    /// <summary>The song title; committed when the title box loses focus, as one undo step.</summary>
    public string SongTitle
    {
        get => Song.Metadata.Title;
        set => _editor.SetTitle(value.Trim().Length == 0 ? Song.Metadata.Title : value.Trim());
    }

    partial void OnZoomChanged(double value)
    {
        var clamped = Math.Round(Math.Clamp(value, MinZoom, MaxZoom), 2);
        if (clamped != value)
            Zoom = clamped;
    }

    /// <summary>Library item the song belongs to; null for a song that was never saved.</summary>
    public int? LibraryItemId
    {
        get;
        private set
        {
            if (field == value)
                return;
            field = value;
            LibraryItemChanged?.Invoke(); // #159: the song's mix (and #158 its backing track) follow the item
        }
    }

    /// <summary>The edited song became another library item (opened, first saved, or a new exercise).</summary>
    public event Action? LibraryItemChanged;

    /// <summary>The mixer (#159): the song's mix, the same one the play view and the alignment page show; set by the main window.</summary>
    public MixerViewModel? Mixer { get; set; }

    /// <summary>Type of the item (badge next to the title); set in the library, new songs are techniques (#17).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TypeText), nameof(IsTechnique))]
    private LibraryItemType _itemType = LibraryItemType.Technique;

    public string TypeText => ItemType == LibraryItemType.Technique ? Strings.TypeTechnique : Strings.TypeSong;
    public bool IsTechnique => ItemType == LibraryItemType.Technique;

    private Task<bool> _lastSave = Task.FromResult(true);

    /// <summary>
    /// Saves the song to the library: a new item (technique, no tags) or the content of the existing one. Saves run one after
    /// another, so a second save (e.g. from the unsaved-changes question) updates the item the first one created.
    /// </summary>
    [RelayCommand]
    public Task<bool> Save() => _lastSave = SaveAfterAsync(_lastSave);

    private async Task<bool> SaveAfterAsync(Task<bool> previous)
    {
        await previous;
        var song = _editor.Song;
        if (LibraryItemId is not { } id || !await _library.UpdateAsync(id, song))
        {
            // Never saved, or the item was deleted in the meantime: store it as a new item.
            LibraryItemId = await _library.AddAsync(song, LibraryItemType.Technique);
            ItemType = LibraryItemType.Technique;
        }
        if (ReferenceEquals(song, _editor.Song))
            _editor.MarkSaved();
        return true;
    }

    /// <summary>
    /// Opens a library item (or a new exercise for null). Unsaved changes are asked about first (save / discard / cancel);
    /// returns false if the user cancelled.
    /// </summary>
    public async Task<bool> OpenAsync(int? itemId)
    {
        if (!await ConfirmLeaveAsync())
            return false;
        if (itemId is { } id && await _library.LoadAsync(id) is { } song)
        {
            ItemType = (await _library.FindAsync(id))?.Type ?? LibraryItemType.Technique;
            LibraryItemId = id;
            Load(song);
        }
        else
        {
            LibraryItemId = null;
            ItemType = LibraryItemType.Technique;
            Load(new Song { Metadata = new SongMetadata(Strings.EditorNewExerciseTitle), InitialTempoBpm = 100, Measures = [new Measure()] });
        }
        return true;
    }

    /// <summary>Asks about unsaved changes; true when the editor may be left (saved, discarded or nothing to save).</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!_editor.IsDirty)
            return true;
        var choice = await _dialogs.AskAsync(new DialogRequest(Strings.DialogUnsavedTitle,
            string.Format(CultureInfo.CurrentCulture, UnsavedFormat, Song.Metadata.Title), Strings.DialogSave, Strings.DialogDiscard, Strings.DialogCancel));
        return choice switch
        {
            DialogChoice.Primary => await Save(),
            DialogChoice.Secondary => true,
            _ => false,
        };
    }

    private async Task RefreshItemTypeAsync()
    {
        if (LibraryItemId is { } id && await _library.FindAsync(id) is { } entry)
            ItemType = entry.Type;
    }

    /// <summary>Starts editing <paramref name="song"/> (history cleared, first bar).</summary>
    public void Load(Song song)
    {
        _toggledBeats.Clear();
        _editor.Load(song);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        EndKitStep();
        _editor.Undo();
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        EndKitStep();
        _editor.Redo();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void PreviousBar() => _editor.PreviousMeasure();

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void NextBar() => _editor.NextMeasure();

    [RelayCommand]
    private void AddBar() => _editor.AddMeasure();

    [RelayCommand]
    private void DuplicateBar() => _editor.DuplicateMeasure();

    [RelayCommand]
    private void DeleteBar() => _editor.DeleteMeasure();

    private void PasteBar()
    {
        if (_clipboard is { } bar)
            _editor.PasteMeasure(bar);
    }

    public void GoToBar(int measureIndex) => _editor.GoTo(measureIndex);

    /// <summary>A press on a cell: toggles it and keeps that state for the cells dragged over until the stroke ends.</summary>
    /// <summary>
    /// A press on a cell (#96). Left on an empty cell adds a note with the brush and keeps adding while dragging over empty
    /// cells; left on a note selects it and applies the brush type to it (also when it is already selected); right removes notes
    /// (also while dragging). Each stroke is one undo step.
    /// </summary>
    public void BeginStroke(int row, int step, bool erase = false)
    {
        EndStroke();
        SetCursor(row, step);
        var instrument = _rows[row];
        var offset = Offset(step);
        var hasNote = _editor.HasNote(instrument, offset);
        if (!erase && hasNote)
        {
            // With a brush the click switches its type on the note (off if it has it already); without one it only selects.
            if (Brush is { } type)
                _editor.ApplyNoteType(instrument, offset, type);
            return; // selecting does not paint further cells
        }
        _strokeSets = !erase;
        _stroke = _editor.BeginStroke();
        _editor.SetNote(instrument, offset, _strokeSets, NewNote(offset, instrument));
    }

    /// <summary>A new note: of the brush type, or a plain hit without a brush.</summary>
    private Note NewNote(long offset, DrumInstrument instrument) => (Brush ?? NoteType.Normal).Create(offset, instrument);

    public void ContinueStroke(int row, int step)
    {
        if (_stroke is null)
            return;
        SetCursor(row, step);
        // Painting adds to empty cells only; erasing removes whatever is there.
        _editor.SetNote(_rows[row], Offset(step), _strokeSets, NewNote(Offset(step), _rows[row]));
    }

    /// <summary>Selects a note clicked in the notation preview: its bar, row and step (#96).</summary>
    public void SelectNote(int measureIndex, DrumInstrument instrument, long offset)
    {
        _editor.GoTo(measureIndex);
        _cursorInstrument = instrument;
        _cursorOffset = offset;
        Refresh();
    }

    /// <summary>The note at the cursor, highlighted in the notation preview; null for an empty cell.</summary>
    [ObservableProperty]
    private NoteRef? _selectedNote;

    public void EndStroke()
    {
        _stroke?.Dispose();
        _stroke = null;
    }

    private long Offset(int step) => _steps[step].Offset;

    private void ToggleAtCursor() =>
        _editor.ToggleNote(_rows[CursorRow], Offset(CursorStep), NewNote(Offset(CursorStep), _rows[CursorRow]));

    /// <summary>A type key: switches the brush to this type, or off when it is the brush already (#99).</summary>
    public void ToggleBrush(NoteType type) => Brush = Brush == type ? null : type;

    /// <summary>The palette's selected entry; none when there is no brush (#99).</summary>
    public NoteTypeOption? SelectedNoteType
    {
        get => NoteTypes.FirstOrDefault(o => o.Type == Brush);
        set => Brush = value?.Type;
    }

    /// <summary>The brush on the selected cell, as a left click: switches its type on the note (Clear types makes it plain),
    /// or adds a note of that type to an empty cell. Without a brush nothing happens (#100).</summary>
    private void ApplyBrushAtCursor()
    {
        if (Brush is { } type)
            _editor.ApplyNoteType(_rows[CursorRow], Offset(CursorStep), type);
    }

    [RelayCommand]
    private void ClearSticking() => _editor.ClearSticking();

    /// <summary>Sets the sticking of the note at the cursor; the same hand again clears it.</summary>
    private void ToggleSticking(Sticking hand) => SetSticking(CursorSticking == hand ? Sticking.None : hand);

    [RelayCommand]
    private void SetSticking(Sticking sticking) => _editor.SetSticking(_rows[CursorRow], Offset(CursorStep), sticking);

    [RelayCommand]
    private void AutoSticking() => _editor.AutoSticking();

    partial void OnBrushChanged(NoteType? value)
    {
        foreach (var option in NoteTypes)
            option.IsSelected = option.Type == value;
        OnPropertyChanged(nameof(SelectedNoteType));
    }

    private void SetAtCursor(bool on) => _editor.SetNote(_rows[CursorRow], Offset(CursorStep), on);

    /// <summary>Moves the cursor; moving past the first or last step continues in the neighbouring bar.</summary>
    private void MoveCursor(int rows, int steps)
    {
        var step = CursorStep + steps;
        if (step < 0 && _editor.MeasureIndex > 0)
        {
            _editor.PreviousMeasure();
            step = StepCount - 1;
        }
        else if (step >= StepCount && _editor.MeasureIndex < Song.Measures.Count - 1)
        {
            _editor.NextMeasure();
            step = 0;
        }
        SetCursor(CursorRow + rows, step);
    }

    private void SetCursor(int row, int step)
    {
        CursorRow = Math.Clamp(row, 0, _rows.Count - 1);
        _cursorInstrument = _rows[CursorRow];
        CursorStep = Math.Clamp(step, 0, StepCount - 1);
        _cursorOffset = Offset(CursorStep);
        Refresh();
    }

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            Update();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Update()
    {
        Song = _editor.Song;
        OnPropertyChanged(nameof(SongTitle));
        _rows = StepGrid.RowsFor(Song, Voices?.Voices);
        var measure = _editor.Measure;
        _steps = StepGrid.Steps(measure, Resolution, Triplets, _toggledBeats.GetValueOrDefault(_editor.MeasureIndex));
        CursorRow = Math.Max(0, _rows.ToList().IndexOf(_cursorInstrument));
        // The step at (or just before) the cursor position.
        CursorStep = Math.Max(0, _steps.ToList().FindLastIndex(s => s.Offset <= _cursorOffset));

        Grid = new StepGridModel(
            _rows.Select(i => new StepGridRow(NoteText.Instrument(i), _steps.Select(s => StepGrid.Cell(measure, i, s.Offset, s.Ticks)).ToList())).ToList(),
            _steps,
            _steps.Select(s => StepGrid.StickingAt(measure, s.Offset)).ToList(),
            Strings.EditorSticking, CursorRow, CursorStep);

        MeasureIndex = _editor.MeasureIndex;
        BarText = $"{MeasureIndex + 1} / {Song.Measures.Count}";
        IsDirty = _editor.IsDirty;
        CanUndo = _editor.CanUndo;
        CanRedo = _editor.CanRedo;
        CanGoBack = MeasureIndex > 0;
        CanGoForward = MeasureIndex < Song.Measures.Count - 1;
        OnPropertyChanged(nameof(TimeSignatureNumerator));
        OnPropertyChanged(nameof(TimeSignatureDenominator));
        OnPropertyChanged(nameof(TempoInput));
        SectionNames = [NoSection, .. Song.Sections.Select(s => s.Name).Distinct()];
        OnPropertyChanged(nameof(SectionInput));
        ShowRepeats(); // #160

        var cursor = _steps[CursorStep];
        var offset = cursor.Offset;
        var label = cursor.Label;
        var beat = cursor.Beat + 1;
        var stepTicks = cursor.Ticks;
        var instrument = NoteText.Instrument(_rows[CursorRow]);
        SelectionText = cursor.IndexInBeat == 0
            ? string.Format(CultureInfo.CurrentCulture, SelectedBeatFormat, instrument, MeasureIndex + 1, beat)
            : string.Format(CultureInfo.CurrentCulture, SelectedStepFormat, instrument, MeasureIndex + 1, label, beat);
        var cursorCell = StepGrid.Cell(measure, _rows[CursorRow], offset, stepTicks);
        SelectionDetail = NoteText.Describe(cursorCell);
        CursorSticking = cursorCell.IsSet ? cursorCell.Notes[0].Sticking : null;
        SelectedNote = cursorCell.IsSet ? new NoteRef(MeasureIndex, cursorCell.Notes[0]) : null;
    }
}

/// <summary>What the editor's Play button plays (#112).</summary>
public enum EditorPlayMode
{
    /// <summary>The current bar (Space; looped with L).</summary>
    Bar,

    /// <summary>From the current bar to the end (Shift+Space).</summary>
    FromBar,

    /// <summary>The whole exercise from the start (Ctrl+Space).</summary>
    Song,
}

/// <summary>An entry of the Play button's menu.</summary>
public sealed record PlayModeOption(EditorPlayMode Mode, string Label, string Gesture);
