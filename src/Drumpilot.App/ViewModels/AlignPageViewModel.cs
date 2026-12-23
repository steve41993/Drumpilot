using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>A bar line on the waveform (#64): the played bar (0-based), where it is in the audio, and whether it is pinned.</summary>
public sealed record WaveBarLine(int Bar, double AudioMs, bool IsAnchor);

/// <summary>A pinned bar in the list: "Bar 17 · 0:42.310" with nudge and remove; "· suggested" until it is moved by hand (#180).</summary>
public sealed record AnchorRow(int Bar, double AudioMs, bool Suggested = false)
{
    public string Text => string.Format(CultureInfo.CurrentCulture, "{0} {1} · {2}", Strings.AlignBar, Bar + 1, AlignPageViewModel.Time(AudioMs))
        + (Suggested ? " · " + Strings.AlignSuggested : "");
}

/// <summary>
/// Backing track alignment (#64): the song's bar lines over the waveform of its recording. Play with the click, tap the downbeats
/// (or drag bar lines) to pin bars to the audio, nudge them; between pinned bars the song plays at the recording's tempo, so a
/// recording that drifts stays together with the click, the drums and the judging. Saved with the library item.
/// </summary>
public sealed partial class AlignPageViewModel : PageViewModel
{
    private static readonly CompositeFormat StartFormat = CompositeFormat.Parse(Strings.AlignStart);
    private static readonly CompositeFormat SpeedFormat = CompositeFormat.Parse(Strings.AlignSpeed);

    private readonly LibraryService _library;
    private readonly IDialogs _dialogs;
    private readonly AudioService _audio;
    private readonly Action _close;
    private Song _song = new() { Metadata = new SongMetadata("") };
    private Timeline _notated = new(new Song { Metadata = new SongMetadata("") });
    private int _itemId;
    private double _baseOffsetMs;
    private double _speed = 1;
    private AlignmentResult _result = new(0, null);
    private string _opened = ""; // the alignment as opened (#181: Cancel asks only when it changed)

    public AlignPageViewModel(CommandRegistry commands, LibraryService library, IDialogs dialogs, AudioService audio, Action close)
        : base(Strings.AlignTitle, CommandScope.Align)
    {
        _library = library;
        _dialogs = dialogs;
        _audio = audio;
        _close = close;
        PlayTip = commands.Register("align.play", Strings.AlignPlay, "Space", CommandScope.Align, () => PlayStopCommand.Execute(null)).TitleWithGesture;
        TapTip = commands.Register("align.tap", Strings.AlignTap, "T", CommandScope.Align, Tap).TitleWithGesture;
        commands.Register("align.cancel", Strings.DialogCancel, "Escape", CommandScope.Align, () => CancelCommand.Execute(null));
        commands.Register("align.save", Strings.AlignSave, "Ctrl+S", CommandScope.Align, () => SaveCommand.Execute(null));
    }

    public string PlayTip { get; }
    public string TapTip { get; }

    [ObservableProperty]
    private string _songTitle = "";

    [ObservableProperty]
    private string _backingName = "";

    /// <summary>The decoded recording, for the waveform; null while it loads.</summary>
    [ObservableProperty]
    private BackingTrack? _track;

    public ObservableCollection<AnchorRow> Anchors { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<WaveBarLine> _barLines = [];

    /// <summary>"The song starts at 0:01.520 in the recording".</summary>
    [ObservableProperty]
    private string _startText = "";

    /// <summary>The audio time being heard while playing, for the playhead; null when stopped.</summary>
    [ObservableProperty]
    private double? _playheadMs;

    /// <summary>The window of the waveform: where it starts and how long it is, in ms.</summary>
    [ObservableProperty]
    private double _viewStartMs;

    [ObservableProperty]
    private double _viewLengthMs = 8000;

    public double DurationMs => Track?.Duration.TotalMilliseconds ?? 0;

    /// <summary>Where the waveform can scroll to: before the recording when the song starts earlier.</summary>
    [ObservableProperty]
    private double _viewMinMs;

    /// <summary>
    /// The mixer (#147): click, the tab's drums (#141) and the recording, in the song's own mix (#66), so the drums can be heard over a
    /// loud recording and the balance is the same in the play view. Set by the main window.
    /// </summary>
    public MixerViewModel? Mixer { get; set; }

    /// <summary>Where playback starts (#140): a time of the recording clicked in the waveform; null = the bar at the left of the view.</summary>
    [ObservableProperty]
    private double? _cursorMs;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private AnchorRow? _selectedAnchor;

    /// <summary>The song as it plays now (with the recording's tempo when bars are pinned).</summary>
    public Song AlignedSong { get; private set; } = new() { Metadata = new SongMetadata("") };

    public AlignmentResult Result => _result;

    /// <summary>The song as written, for the notation under the waveform (#145); its bars do not move with the alignment.</summary>
    public Song NotationSong { get; private set; } = new() { Metadata = new SongMetadata("") };

    /// <summary>The played bars of the song, for the notation cursor.</summary>
    public Timeline Notated => _notated;

    /// <summary>The song tick heard now while playing (#145); null when stopped.</summary>
    public double? HeardTick { get; private set; }

    /// <summary>The tick at the left of the waveform, so the notation shows the same bars when stopped (#145).</summary>
    public double ViewTick => TickAt(ViewStartMs);

    /// <summary>The tick of the play cursor, if one is set (#140, shown in the notation too).</summary>
    public double? CursorTick => CursorMs is { } ms ? TickAt(ms) : null;

    /// <summary>A click on a bar of the notation (#145): playback starts at its first time in the song.</summary>
    public void JumpToBar(int writtenIndex)
    {
        var played = _notated.Measures.ToList().FindIndex(m => m.WrittenIndex == writtenIndex);
        if (played >= 0 && played < BarLines.Count)
            JumpTo(BarLines[played].AudioMs);
    }

    /// <summary>Opens a song with its backing track; the recording is decoded in the background.</summary>
    public async Task OpenAsync(int itemId, Song song, BackingInfo backing)
    {
        _itemId = itemId;
        _song = song with { PlayedTempo = null };
        _notated = new Timeline(_song);
        NotationSong = _song;
        OnPropertyChanged(nameof(NotationSong));
        _baseOffsetMs = backing.OffsetMs;
        _speed = backing.Speed;
        SongTitle = song.Metadata.Title;
        BackingName = backing.Name;
        Anchors.Clear();
        foreach (var anchor in backing.Anchors.OrderBy(a => a.Bar))
            Anchors.Add(new AnchorRow(anchor.Bar, anchor.AudioMs));
        SuggestText = "";
        Recompute();
        _opened = Snapshot();
        Track = null;
        await _audio.SetBackingAsync(_library.MediaPath(backing.File), AlignedSong, _result.OffsetMs, _library.DrumlessOf(backing)?.Path); // #157
        Track = _audio.Backing;
        OnPropertyChanged(nameof(DurationMs));
        ViewStartMs = Math.Max(ViewMinMs, _result.OffsetMs - 1000);
    }

    // The anchors changed: offset, tempo, bar lines; the sound follows at once.
    private void Recompute()
    {
        _result = BackingAlignment.Of(_notated, [.. Anchors.Select(a => new BackingAnchor(a.Bar, a.AudioMs))], _baseOffsetMs, _speed);
        AlignedSong = _result.Tempo is { } tempo ? _song with { PlayedTempo = tempo } : _song;
        var map = _result.Tempo ?? _notated.TempoMap;
        var pinned = Anchors.Select(a => a.Bar).ToHashSet();
        BarLines = _notated.Measures.Select((m, i) => new WaveBarLine(i, _result.OffsetMs + map.ToSeconds(m.StartTick) * 1000, pinned.Contains(i))).ToList();
        ViewMinMs = Math.Min(0, (BarLines.Count > 0 ? BarLines[0].AudioMs : 0) - 1000);
        StartText = string.Format(CultureInfo.CurrentCulture, StartFormat, Time(_result.OffsetMs));
        var bpm = _notated.TempoMap.TempoAt(0);
        SpeedText = string.Format(CultureInfo.CurrentCulture, SpeedFormat, bpm, bpm * _speed, _speed * 100);
        var song = AlignedSong;
        if (_audio.Backing is { } track)
        {
            track.OffsetMs = _result.OffsetMs;
            _audio.RetargetBacking(song);
        }
        if (IsPlaying)
            _audio.SongChanged(song); // the click and the backing track go on at the same place
        OnPropertyChanged(nameof(AlignedSong));
    }

    /// <summary>Pins a played bar to a time of the recording (a tap, a dragged bar line).</summary>
    public void Pin(int bar, double audioMs)
    {
        if (bar < 0 || bar >= _notated.Measures.Count)
            return;
        var existing = Anchors.FirstOrDefault(a => a.Bar == bar);
        var row = new AnchorRow(bar, Math.Round(audioMs, 1));
        if (existing is not null)
            Anchors[Anchors.IndexOf(existing)] = row;
        else
        {
            var index = Anchors.TakeWhile(a => a.Bar < bar).Count();
            Anchors.Insert(index, row);
        }
        SelectedAnchor = row;
        Recompute();
    }

    /// <summary>Tap (T) while playing: the bar whose downbeat is nearest is pinned where the recording is heard now.</summary>
    public void Tap()
    {
        if (!IsPlaying || !_audio.IsPlaying)
            return; // stopped, or still being prepared (#234)
        var tick = _audio.HeardTick();
        TapAt(tick);
    }

    internal void TapAt(double tick)
    {
        var measures = _notated.Measures;
        if (measures.Count == 0 || tick < 0)
            return;
        var nearest = Enumerable.Range(0, measures.Count).MinBy(i => Math.Abs(measures[i].StartTick - tick));
        var half = _song.Measures[measures[nearest].WrittenIndex].Length / 2.0;
        if (Math.Abs(measures[nearest].StartTick - tick) > half)
            return;
        Pin(nearest, _result.AudioMsAt(tick, _notated.TempoMap));
    }

    [RelayCommand]
    private void Nudge(string ms) => NudgeBy(double.Parse(ms, CultureInfo.InvariantCulture));

    internal void NudgeBy(double ms)
    {
        if (SelectedAnchor is { } anchor)
            Pin(anchor.Bar, anchor.AudioMs + ms);
        else if (Anchors.Count == 0)
        {
            _baseOffsetMs += ms; // no bar pinned yet: the offset moves
            Recompute();
        }
    }

    /// <summary>"Speed 117 → 116.77 BPM (99.80 %)": the song against the recording outside the pinned stretches (#139).</summary>
    [ObservableProperty]
    private string _speedText = "";

    /// <summary>The song's relative speed (1 = as written).</summary>
    public double Speed => _speed;

    /// <summary>Changes the relative speed by a percentage (e.g. "-0.1"), so the bar lines move until the end of the song lines up.</summary>
    [RelayCommand]
    private void ChangeSpeed(string percent) => SetSpeed(_speed + double.Parse(percent, CultureInfo.InvariantCulture) / 100);

    internal void SetSpeed(double speed)
    {
        _speed = Math.Clamp(Math.Round(speed, 6), 0.5, 2);
        Recompute();
        OnPropertyChanged(nameof(Speed));
    }

    /// <summary>What the suggestion found (#180): where the recording drifts and where the tab does not fit it; empty before one.</summary>
    [ObservableProperty]
    private string _suggestText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AutoAlignCommand))]
    private bool _isAligning;

    partial void OnTrackChanged(BackingTrack? value) => AutoAlignCommand.NotifyCanExecuteChanged();

    private bool CanAutoAlign() => Track is not null && !IsAligning;

    /// <summary>Auto-align's tolerance in ms (Settings → Audio, #180); set by the main window.</summary>
    public Func<double> ToleranceMs { get; set; } = () => AlignmentAnalysis.DefaultToleranceMs;

    /// <summary>
    /// Assisted alignment (#180): listens to the recording's drums (without the rest of the band when a drumless version exists),
    /// follows the tab's hits through them and replaces the pins with the suggested ones, at a speed of 100 %. Nothing is saved
    /// until "Save alignment".
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAutoAlign))]
    private async Task AutoAlign()
    {
        if (Track is not { } track)
            return;
        IsAligning = true;
        SuggestText = Strings.AlignSuggesting;
        try
        {
            var (timeline, song, rate) = (_notated, _song, track.SampleRate);
            var result = await Task.Run(() => AlignmentAnalysis.Suggest(timeline, song, track.Drums(), rate, ToleranceMs()));
            if (result.Pins.Count == 0)
            {
                SuggestText = Strings.AlignSuggestNone;
                return;
            }
            Anchors.Clear();
            foreach (var pin in result.Pins)
                Anchors.Add(new AnchorRow(pin.Bar, pin.AudioMs, Suggested: true));
            SelectedAnchor = null;
            _speed = 1;
            OnPropertyChanged(nameof(Speed));
            Recompute();
            ViewStartMs = Math.Max(ViewMinMs, result.Pins[0].AudioMs - 1000);
            SuggestText = Describe(result);
        }
        finally
        {
            IsAligning = false;
        }
    }

    private static readonly CompositeFormat SuggestDriftFormat = CompositeFormat.Parse(Strings.AlignSuggestDrift);
    private static readonly CompositeFormat SuggestPoorFormat = CompositeFormat.Parse(Strings.AlignSuggestPoor);

    // "Bars 36–45 (Verse 1): the recording gets 0.30 s ahead, about 140 BPM instead of 138." per drift, and where the tab fits poorly.
    private string Describe(AlignmentSuggestion result)
    {
        var culture = CultureInfo.CurrentCulture;
        var lines = new List<string>();
        var map = _notated.TempoMap;
        for (var k = 1; k < result.Stretches.Count; k++)
        {
            var (before, after) = (result.Stretches[k - 1], result.Stretches[k]);
            var (from, to) = (before.LastBar + 1, after.FirstBar);
            var notated = map.ToSeconds(_notated.Measures[to].StartTick) - map.ToSeconds(_notated.Measures[from].StartTick);
            var change = after.LagSeconds - before.LagSeconds;
            var bpm = map.TempoAt(_notated.Measures[from].StartTick);
            var section = SectionAt(from) is { } name ? " (" + name + ")" : "";
            lines.Add(string.Format(culture, SuggestDriftFormat, from + 1, to, section, Math.Abs(change),
                change < 0 ? Strings.AlignSuggestAhead : Strings.AlignSuggestBehind, bpm * notated / (notated + change), bpm));
        }
        var poor = result.Bars.Where(b => b.Poor).Select(b => b.Bar).ToList();
        if (poor.Count > 0)
            lines.Add(string.Format(culture, SuggestPoorFormat, Ranges(poor)));
        return lines.Count == 0 ? Strings.AlignSuggestSteady : string.Join("\n", lines);
    }

    private string? SectionAt(int bar)
    {
        var written = _notated.Measures[bar].WrittenIndex;
        return _song.Sections.FirstOrDefault(s => s.FirstMeasure <= written && written <= s.LastMeasure)?.Name;
    }

    // "36–39, 43, 45" (1-based).
    private static string Ranges(List<int> bars)
    {
        var parts = new List<string>();
        for (var i = 0; i < bars.Count;)
        {
            var j = i;
            while (j + 1 < bars.Count && bars[j + 1] == bars[j] + 1)
                j++;
            parts.Add(j == i ? (bars[i] + 1).ToString(CultureInfo.CurrentCulture) : $"{bars[i] + 1}–{bars[j] + 1}");
            i = j + 1;
        }
        return string.Join(", ", parts);
    }

    [RelayCommand]
    private void RemoveAnchor(AnchorRow? row)
    {
        if ((row ?? SelectedAnchor) is not { } anchor)
            return;
        _baseOffsetMs = _result.OffsetMs; // the song does not jump when the last pin goes
        Anchors.Remove(anchor);
        SelectedAnchor = null;
        Recompute();
    }

    /// <summary>Plays from the bar at the left of the waveform (the click and the recording, not the drums).</summary>
    [RelayCommand(AllowConcurrentExecutions = true)] // the second press stops what the first one plays (#138)
    private async Task PlayStop()
    {
        if (IsPlaying)
        {
            _audio.Stop();
            return;
        }
        var map = _result.Tempo ?? _notated.TempoMap;
        var startSeconds = Math.Max(0, (ViewStartMs - _result.OffsetMs) / 1000);
        var bar = _notated.Measures.LastOrDefault(m => map.ToSeconds(m.StartTick) <= startSeconds + 0.001);
        var from = CursorMs is { } cursor ? TickAt(cursor) : bar?.StartTick ?? 0;
        IsPlaying = true;
        // #141, #147: the click, the tab's drums and the recording as the mixer has them.
        try
        {
            await _audio.PlayAsync(AlignedSong, from, null);
        }
        finally
        {
            IsPlaying = false;
            PlayheadMs = null;
            HeardTick = null;
        }
    }

    /// <summary>A click in the waveform (#140): playback starts there, or jumps there at once while playing.</summary>
    public void JumpTo(double ms)
    {
        CursorMs = ms;
        SelectedAnchor = null;
        if (IsPlaying)
            _audio.Seek(TickAt(ms));
    }

    // The song tick heard at a time of the recording (the song's start before it begins).
    internal long TickAt(double ms)
    {
        var tick = (_result.Tempo ?? _notated.TempoMap).ToTicks((ms - _result.OffsetMs) / 1000);
        return (long)Math.Clamp(Math.Round(tick), 0, Math.Max(0, _notated.TotalTicks - 1));
    }

    /// <summary>Called every frame while playing (by the view): the playhead, and the waveform follows it.</summary>
    public void UpdatePlayhead()
    {
        if (!IsPlaying)
            return;
        var position = _audio.HeardPosition();
        HeardTick = position.Tick;
        var ms = _result.AudioMsAt(position.Tick, _notated.TempoMap);
        PlayheadMs = ms;
        if (ms > ViewStartMs + 0.85 * ViewLengthMs || ms < ViewStartMs)
            ViewStartMs = Math.Max(ViewMinMs, ms - 0.15 * ViewLengthMs);
    }

    [RelayCommand]
    private void Zoom(string factor) => ViewLengthMs = Math.Clamp(ViewLengthMs * double.Parse(factor, CultureInfo.InvariantCulture), 1000, 120_000);

    [RelayCommand]
    private async Task Save()
    {
        if (IsPlaying)
            _audio.Stop();
        await _library.SetBackingAlignmentAsync(_itemId, _result.OffsetMs, [.. Anchors.Select(a => new BackingAnchor(a.Bar, a.AudioMs))], _speed);
        _close();
    }

    // What is saved: the start, the pins and the speed.
    private string Snapshot() => string.Create(CultureInfo.InvariantCulture,
        $"{_result.OffsetMs:0.###}|{_speed:0.######}|{string.Join(";", Anchors.Select(a => $"{a.Bar}@{a.AudioMs:0.###}"))}");

    /// <summary>The alignment differs from the saved one.</summary>
    public bool HasChanges => Snapshot() != _opened;

    /// <summary>
    /// Cancel (button, Esc) closes the page; with unsaved changes it asks first (#181: easily hit by accident): save, discard or
    /// keep aligning.
    /// </summary>
    [RelayCommand]
    private async Task Cancel()
    {
        if (HasChanges)
        {
            var choice = await _dialogs.AskAsync(new DialogRequest(Strings.DialogUnsavedTitle, Strings.AlignUnsaved, Strings.AlignSave,
                Strings.DialogDiscard, Strings.AlignKeepAligning));
            if (choice == DialogChoice.Primary)
            {
                await Save();
                return;
            }
            if (choice != DialogChoice.Secondary)
                return;
        }
        if (IsPlaying)
            _audio.Stop();
        _close();
    }

    /// <summary>
    /// Starts over (#181): every pin goes, suggested or set by hand, the speed is 100 % and the song starts at 0:00, after asking.
    /// Nothing is saved until "Save alignment".
    /// </summary>
    [RelayCommand]
    private async Task ResetAlignment()
    {
        if (Anchors.Count == 0 && Math.Abs(_speed - 1) < 1e-9 && Math.Abs(_result.OffsetMs) < 1e-9)
            return;
        if (await _dialogs.AskAsync(new DialogRequest(Strings.AlignResetTitle, Strings.AlignResetMessage, Strings.AlignReset, null, Strings.DialogCancel))
            != DialogChoice.Primary)
            return;
        Anchors.Clear();
        SelectedAnchor = null;
        _speed = 1;
        _baseOffsetMs = 0;
        SuggestText = "";
        OnPropertyChanged(nameof(Speed));
        Recompute();
    }

    /// <summary>"0:42.310".</summary>
    internal static string Time(double ms)
    {
        var sign = ms < 0 ? "−" : "";
        var t = TimeSpan.FromMilliseconds(Math.Abs(ms));
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds:000}");
    }
}
