using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Audio;
using Drumpilot.Audio.Stems;
using Drumpilot.Core.Music;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// #169: lines up a drumless file the user brought (UVR, MVSEP, another upload) with the song's recording, so the "Rec. drums"
/// level can blend the two. It is aligned to the recording, not to the song: the song already follows the recording (#64). The
/// two waveforms one above the other, the offset found by cross-correlation (Auto) and nudged by hand, and listening to the
/// recording, the drumless file or both half and half (a misalignment sounds doubled). Saving stores it aligned next to the recording.
/// </summary>
public sealed partial class DrumlessAlignPageViewModel : PageViewModel
{
    private static readonly CompositeFormat StartsAfterFormat = CompositeFormat.Parse(Strings.DrumlessAlignStartsAfter);
    private static readonly CompositeFormat StartsBeforeFormat = CompositeFormat.Parse(Strings.DrumlessAlignStartsBefore);
    private static readonly CompositeFormat DriftFormat = CompositeFormat.Parse(Strings.DrumlessAlignDrift);
    private const double SongBpm = 120; // the silent song that drives the transport: 2 s a bar

    private readonly AudioService _audio;
    private readonly Action<bool> _close;
    private string _backingPath = "";
    private bool _isNew;
    private float[] _recording = [];
    private float[] _source = [];
    private int _rate;
    private Song? _song;

    public DrumlessAlignPageViewModel(CommandRegistry commands, AudioService audio, Action<bool> close)
        : base(Strings.DrumlessAlignTitle, CommandScope.DrumlessAlign)
    {
        (_audio, _close) = (audio, close);
        PlayTip = commands.Register("drumless.play", Strings.AlignPlay, "Space", CommandScope.DrumlessAlign, () => PlayStopCommand.Execute(null)).TitleWithGesture;
        commands.Register("drumless.cancel", Strings.DialogCancel, "Escape", CommandScope.DrumlessAlign, () => CancelCommand.Execute(null));
        commands.Register("drumless.save", Strings.AlignSave, "Ctrl+S", CommandScope.DrumlessAlign, () => SaveCommand.Execute(null));
        audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioService.IsPlaying))
                OnPropertyChanged(nameof(IsPlaying));
        };
        _selectedPart = Parts[2];
    }

    public string PlayTip { get; }

    /// <summary>"Radio · Drumless (UVR).wav"</summary>
    [ObservableProperty]
    private string _subtitle = "";

    /// <summary>The recording's waveform.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationMs))]
    private BackingTrack? _recordingTrack;

    /// <summary>The drumless file as it lines up now.</summary>
    [ObservableProperty]
    private BackingTrack? _drumlessTrack;

    public double DurationMs => RecordingTrack?.Duration.TotalMilliseconds ?? 0;

    [ObservableProperty]
    private double _viewStartMs;

    [ObservableProperty]
    private double _viewLengthMs = 20_000;

    [ObservableProperty]
    private double? _playheadMs;

    [ObservableProperty]
    private double? _cursorMs;

    /// <summary>Where the drumless file's start lies in the recording, in ms.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffsetText))]
    private double _offsetMs;

    /// <summary>"Starts 1.234 s into the recording" or "Starts 0.500 s before the recording".</summary>
    public string OffsetText => string.Format(CultureInfo.CurrentCulture, OffsetMs >= 0 ? StartsAfterFormat : StartsBeforeFormat,
        (Math.Abs(OffsetMs) / 1000).ToString("0.000", CultureInfo.CurrentCulture));

    /// <summary>A warning when the two drift apart (another edit or tempo): blending them would not work.</summary>
    [ObservableProperty]
    private string _driftText = "";

    /// <summary>Loading, finding the offset, saving; empty when ready.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(AutoCommand), nameof(PlayStopCommand))]
    private string _status = "";

    public bool IsReady => Status.Length == 0 && RecordingTrack is not null;

    public bool IsPlaying => _audio.IsPlaying;

    public IReadOnlyList<BackingPartOption> Parts { get; } =
    [
        new(BackingPart.Full, Strings.DrumlessAlignRecording),
        new(BackingPart.NoDrums, Strings.DrumlessAlignDrumless),
        new(BackingPart.Both, Strings.DrumlessAlignBoth),
    ];

    /// <summary>What plays: the recording, the drumless file, or both half and half (default: a misalignment is heard as doubling).</summary>
    [ObservableProperty]
    private BackingPartOption _selectedPart;

    partial void OnSelectedPartChanged(BackingPartOption value) => _audio.BackingPart = value.Part;

    /// <summary>
    /// Opens the drumless file <paramref name="sourcePath"/> against the recording <paramref name="backingPath"/>: at
    /// <paramref name="offsetMs"/> when it was aligned before, else where the cross-correlation finds it.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task OpenAsync(string backingPath, string sourcePath, string title, double? offsetMs, bool isNew)
    {
        var opening = ++_opening;
        try
        {
            await LoadAsync(opening, backingPath, sourcePath, title, offsetMs, isNew);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (opening == _opening)
                Cancel(); // #235: a file that cannot be decoded: back to the library, which says why
            throw;
        }
    }

    private int _opening; // the opening going on: one that was left does not go on with its recordings

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task LoadAsync(int opening, string backingPath, string sourcePath, string title, double? offsetMs, bool isNew)
    {
        (_backingPath, _isNew, _sourcePath) = (backingPath, isNew, sourcePath);
        (RecordingTrack, DrumlessTrack, DriftText, PlayheadMs, CursorMs, ViewStartMs) = (null, null, "", null, null, 0);
        Subtitle = title;
        Status = Strings.DrumlessAlignLoading;
        _rate = (await _audio.EnsureEngineAsync())?.SampleRate ?? IDrumSeparator.SampleRate;
        var decoded = await Task.Run(() => (BackingTrack.Decode(backingPath, _rate).Samples.ToArray(), BackingTrack.Decode(sourcePath, _rate).Samples.ToArray()));
        if (opening != _opening)
            return;
        (_recording, _source) = decoded;
        RecordingTrack = new BackingTrack(_recording, _rate);
        var seconds = RecordingTrack.Duration.TotalSeconds;
        _song = new Song
        {
            Metadata = new SongMetadata(title), InitialTempoBpm = SongBpm,
            Measures = [.. Enumerable.Range(0, (int)Math.Ceiling(seconds / (240 / SongBpm)) + 1).Select(_ => new Measure())],
        };
        _audio.BackingPart = SelectedPart.Part;
        if (offsetMs is { } saved)
        {
            OffsetMs = saved;
            Status = "";
            Show();
        }
        else
            await FindAsync(sourcePath);
    }

    private string _sourcePath = "";

    // The offset by cross-correlation, on the files at 44.1 kHz (as stored).
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task FindAsync(string sourcePath)
    {
        _sourcePath = sourcePath;
        Status = Strings.DrumlessAlignFinding;
        var (backingPath, opening) = (_backingPath, _opening);
        var found = await Task.Run(() => DrumlessAlignment.Find(BackingTrack.Decode(backingPath, IDrumSeparator.SampleRate).Samples.ToArray(),
            BackingTrack.Decode(sourcePath, IDrumSeparator.SampleRate).Samples.ToArray()));
        if (opening != _opening)
            return; // left meanwhile
        OffsetMs = Math.Round(found.OffsetMs, 1);
        DriftText = found.Drifts ? string.Format(CultureInfo.CurrentCulture, DriftFormat, Math.Round(Math.Abs(found.DriftMs))) : "";
        Status = "";
        Show();
        ViewStartMs = Math.Max(0, OffsetMs - 1000);
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private Task Auto() => FindAsync(_sourcePath.Length > 0 ? _sourcePath : Drumless.Own(_backingPath)?.SourcePath ?? "");

    /// <summary>Moves the drumless file by a number of ms ("-10", "1", …).</summary>
    [RelayCommand]
    private void Nudge(string ms)
    {
        if (!IsReady)
            return;
        OffsetMs = Math.Round(OffsetMs + double.Parse(ms, CultureInfo.InvariantCulture), 1);
        Show();
    }

    // The drumless file at the current offset, as the waveform and in the playing track (blended with the recording).
    private void Show()
    {
        var shifted = DrumlessAlignment.Shift(_source, _recording.Length / 2, OffsetMs, _rate);
        DrumlessTrack = new BackingTrack(shifted, _rate);
        _audio.UseBackingTrack(new BackingTrack(_recording, _rate, shifted), _song);
        _audio.BackingPart = SelectedPart.Part;
        OnPropertyChanged(nameof(IsReady));
    }

    private static double TicksPerMs => SongBpm / 60 * Ticks.PerQuarter / 1000;

    /// <summary>Plays from the cursor (or the start of the view), or stops.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PlayStop()
    {
        if (_audio.IsPlaying || _audio.IsPreparing)
        {
            _audio.Stop();
            return;
        }
        if (_song is null || !IsReady)
            return;
        var from = Math.Max(0, CursorMs ?? ViewStartMs);
        await _audio.PlayAsync(_song, (long)(from * TicksPerMs), null, metronome: new Drumpilot.Audio.MetronomeSettings { Enabled = false, CountInBars = 0 });
        PlayheadMs = null;
    }

    /// <summary>A click on a waveform: playback goes on from there.</summary>
    public void JumpTo(double ms)
    {
        CursorMs = Math.Clamp(ms, 0, DurationMs);
        if (_audio.IsPlaying)
            _audio.Seek((long)(CursorMs.Value * TicksPerMs));
    }

    /// <summary>Called by the view every frame: the playhead follows what is heard, and the view follows the playhead.</summary>
    public void UpdatePlayhead()
    {
        if (!_audio.IsPlaying)
            return;
        var ms = _audio.HeardTick() / TicksPerMs;
        PlayheadMs = ms;
        if (ms > ViewStartMs + 0.85 * ViewLengthMs || ms < ViewStartMs)
            ViewStartMs = Math.Max(0, ms - 0.15 * ViewLengthMs);
    }

    [RelayCommand]
    private void Zoom(string factor) => ViewLengthMs = Math.Clamp(ViewLengthMs * double.Parse(factor, CultureInfo.InvariantCulture), 500, 120_000);

    [RelayCommand(CanExecute = nameof(IsReady))]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task Save()
    {
        _audio.Stop();
        Status = Strings.DrumlessAlignSaving;
        var (backing, offset) = (_backingPath, OffsetMs);
        await Task.Run(() => Drumless.SaveOwn(backing, offset));
        Leave(saved: true);
    }

    /// <summary>Leaves without saving; a file that was just brought is dropped again.</summary>
    [RelayCommand]
    private void Cancel()
    {
        _audio.Stop();
        if (_isNew)
            Drumless.DeleteOwn(_backingPath);
        Leave(saved: false);
    }

    private void Leave(bool saved)
    {
        _opening++;
        _audio.UseBackingTrack(null, null);
        Status = "";
        (_recording, _source) = ([], []);
        (RecordingTrack, DrumlessTrack) = (null, null);
        _close(saved);
    }

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(IsReady));
}
