using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Audio;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Data;
using Drumpilot.Midi;

namespace Drumpilot.App.ViewModels;

public enum CalibrationStep
{
    CheckSound,
    PlayAlong,
    Apply,
}

/// <summary>One click of the play-along test: count-in, waiting, or the measured offset.</summary>
public sealed partial class ClickCircle(int number, bool isCountIn) : ObservableObject
{
    public int Number { get; } = number;
    public bool IsCountIn { get; } = isCountIn;

    /// <summary>"count-in", "+13 ms" or empty.</summary>
    [ObservableProperty]
    private string _caption = isCountIn ? Strings.LatencyCountIn : "";

    [ObservableProperty]
    private bool _isHit;

    [ObservableProperty]
    private bool _isCurrent;
}

/// <summary>A dot of the offset plot (pixels within the plot area).</summary>
public sealed record PlotDot(double Left, double Top);

/// <summary>
/// Settings → Latency (mockup 09, #28). Compensation by default = the output latency the driver reports + the MIDI input's latency
/// (an estimate, editable per input) + a manual fine-tune. The optional play-along test (16 clicks at 90 BPM, 4 counted in) measures
/// the raw mean offset and splits it into the estimated hardware part and the player's own part; "Apply all" moves the player's
/// part into the fine-tune, otherwise it stays visible in the statistics (owner decision on #28).
/// </summary>
public sealed partial class LatencyViewModel : ObservableObject
{
    public const double PlotWidth = 390;
    public const double PlotRangeMs = 60; // ±

    private static readonly CompositeFormat OffsetFormat = CompositeFormat.Parse(Strings.LatencyOffset);
    private static readonly CompositeFormat SignedFormat = CompositeFormat.Parse(Strings.LatencySigned);
    private static readonly CompositeFormat InputDefaultFormat = CompositeFormat.Parse(Strings.LatencyInputDefault);
    private static readonly CompositeFormat MsFormat = CompositeFormat.Parse(Strings.LatencyMs);
    private static readonly CompositeFormat ValidFormat = CompositeFormat.Parse(Strings.LatencyValid);
    private static readonly CompositeFormat SplitFormat = CompositeFormat.Parse(Strings.LatencySplit);
    private static readonly CompositeFormat TotalFormat = CompositeFormat.Parse(Strings.LatencyTotal);
    private static readonly CompositeFormat InstructionFormat = CompositeFormat.Parse(Strings.LatencyInstruction);
    private static readonly CompositeFormat DevicesFormat = CompositeFormat.Parse(Strings.LatencyDevices);
    private static readonly CompositeFormat MeanLabelFormat = CompositeFormat.Parse(Strings.LatencyMeanLabel);

    private readonly AudioService _audio;
    private readonly MidiService _midi;
    private readonly SettingsStore _store;
    private readonly Action<Action> _post;
    private LatencyCalibration _calibration = new();
    private bool _filling;

    public LatencyViewModel(AudioService audio, MidiService midi, SettingsStore store, Action<Action> post)
    {
        _audio = audio;
        _midi = midi;
        _store = store;
        _post = post;
        Circles = Enumerable.Range(1, _calibration.Clicks).Select(n => new ClickCircle(n, n <= _calibration.CountIn)).ToList();
        Instruction = string.Format(CultureInfo.CurrentCulture, InstructionFormat, _calibration.Clicks, _calibration.Bpm, _calibration.CountIn);
        midi.KitEventReceived += e =>
        {
            // On the driver thread: read the engine position right away, then judge on the UI thread.
            if (IsRunning && e.Kind == KitEventKind.Hit && audio.SongMsAt(e.Timestamp) is { } ms)
                post(() => Add(ms));
        };
    }

    public IReadOnlyList<ClickCircle> Circles { get; }

    /// <summary>"16 clicks at 90 BPM · play relaxed, like you normally do. The first 4 clicks are a count-in and are ignored."</summary>
    public string Instruction { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCheckStep), nameof(IsPlayStep), nameof(IsApplyStep))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private CalibrationStep _step;

    public bool IsCheckStep => Step == CalibrationStep.CheckSound;
    public bool IsPlayStep => Step == CalibrationStep.PlayAlong;
    public bool IsApplyStep => Step == CalibrationStep.Apply;

    /// <summary>The clicks are playing and hits are measured.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isRunning;

    /// <summary>What is missing before the test can start, or that it is ready.</summary>
    [ObservableProperty]
    private string _checkStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _isReady;

    /// <summary>"Input: Alesis 3 · Output: WASAPI: Windows default".</summary>
    [ObservableProperty]
    private string _devices = "";

    [ObservableProperty]
    private string _meanText = "—";

    [ObservableProperty]
    private string _meanHint = "";

    [ObservableProperty]
    private string _spreadText = "—";

    [ObservableProperty]
    private string _validText = "";

    [ObservableProperty]
    private string _splitText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyAllCommand))]
    private double? _playerMs;

    [ObservableProperty]
    private IReadOnlyList<PlotDot> _dots = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMean))]
    private double _meanLeft = -100;

    public bool HasMean => MeanLeft >= 0;

    [ObservableProperty]
    private string _meanLabel = "";

    [ObservableProperty]
    private string _outputLatencyText = "";

    /// <summary>The input's latency in ms as text (editable; empty = the default estimate).</summary>
    [ObservableProperty]
    private string _inputLatency = "";

    [ObservableProperty]
    private string _inputLatencyHint = "";

    /// <summary>Manual shift of all hits, −50 … +50 ms (negative = earlier).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FineTuneText))]
    private double _fineTuneMs;

    public string FineTuneText => Ms(FineTuneMs);

    /// <summary>"Hits are shifted by −14.0 ms: output −5.8 · MIDI −3.0 · fine-tune −5.2".</summary>
    [ObservableProperty]
    private string _totalText = "";

    public bool IsLoaded { get; private set; }

    /// <summary>Starts the engine (for its latency) and loads the input's settings; called when the tab is shown.</summary>
    public async Task LoadAsync()
    {
        IsLoaded = true;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_midi.OpenPort is not null)
            await _midi.LoadDeviceProfileAsync();
        else
            await _midi.EnsureOpenAsync(); // a failure is reported below
        var engine = await _audio.EnsureEngineAsync();
        var output = _store.Load().Audio.Driver ?? AudioOutputSettings.WindowsDefault;
        Devices = string.Format(CultureInfo.CurrentCulture, DevicesFormat, _midi.OpenPort ?? "—", output);
        IsReady = engine is not null && _midi.OpenPort is not null;
        CheckStatus = engine is null ? _audio.Error ?? Strings.LatencyNoAudio
            : _midi.OpenPort is null ? Strings.LatencyNoMidi
            : Strings.LatencyReady;
        ShowSettings();
        ShowResult();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        _calibration = new LatencyCalibration();
        foreach (var circle in Circles)
        {
            circle.IsHit = false;
            circle.IsCurrent = false;
            circle.Caption = circle.IsCountIn ? Strings.LatencyCountIn : "";
        }
        ShowResult();
        Step = CalibrationStep.PlayAlong;
        IsRunning = true;
        // Plain quarter clicks (the player's sounds and volume), no count-in of its own: the first 4 clicks are the count-in.
        var metronome = _store.Load().Metronome with { Enabled = true, Subdivision = Subdivision.None, CountInBars = 0, SpokenCountIn = false };
        _audio.TempoFactor = 1;
        try
        {
            await _audio.PlayAsync(ClickSong(_calibration), 0, null, metronome: metronome);
        }
        finally
        {
            IsRunning = false;
            foreach (var circle in Circles)
                circle.IsCurrent = false;
            Step = _calibration.Valid.Count > 0 ? CalibrationStep.Apply : CalibrationStep.CheckSound;
            if (_calibration.Valid.Count == 0)
                CheckStatus = Strings.LatencyNoHits;
        }
    }

    private bool CanStart() => IsReady && !IsRunning;

    [RelayCommand]
    private void StopTest() => _audio.Stop();

    [RelayCommand]
    private Task RestartAsync() => StartAsync();

    /// <summary>Moves the player's own part of the measured offset into the fine-tune, so the mean becomes 0.</summary>
    [RelayCommand(CanExecute = nameof(CanApplyAll))]
    private Task ApplyAllAsync() => SetFineTuneAsync(Math.Round(-PlayerMs!.Value));

    private bool CanApplyAll() => PlayerMs is not null;

    [RelayCommand]
    private Task NudgeAsync(string delta) => SetFineTuneAsync(FineTuneMs + double.Parse(delta, CultureInfo.InvariantCulture));

    [RelayCommand]
    private Task ResetFineTuneAsync() => SetFineTuneAsync(0);

    partial void OnFineTuneMsChanged(double value)
    {
        if (!_filling)
            _ = SaveAsync(_midi.Latency with { FineTuneMs = Math.Round(value) });
    }

    partial void OnInputLatencyChanged(string value)
    {
        if (_filling)
            return;
        if (string.IsNullOrWhiteSpace(value))
            _ = SaveAsync(_midi.Latency with { InputLatencyMs = null });
        else if (double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var ms) && ms is >= 0 and <= 100)
            _ = SaveAsync(_midi.Latency with { InputLatencyMs = ms });
    }

    /// <summary>Called every frame by the view while the test runs: highlights the click that sounds now.</summary>
    public void Update()
    {
        if (!IsRunning)
            return;
        var position = _audio.HeardPosition();
        var current = (int)Math.Floor(position.Tick / Ticks.PerQuarter + 0.5);
        foreach (var circle in Circles)
            circle.IsCurrent = circle.Number - 1 == current;
    }

    /// <summary>A hit at raw song time <paramref name="ms"/> (tests call it directly).</summary>
    internal void Add(double ms)
    {
        if (_calibration.Add(ms) is not { } tap)
            return;
        var circle = Circles[tap.Click];
        circle.IsHit = true;
        circle.Caption = string.Format(CultureInfo.CurrentCulture, OffsetFormat, tap.OffsetMs);
        ShowResult();
    }

    private async Task SetFineTuneAsync(double ms)
    {
        ms = Math.Clamp(ms, -PlotRangeMs + 10, PlotRangeMs - 10);
        await SaveAsync(_midi.Latency with { FineTuneMs = ms });
    }

    private async Task SaveAsync(DeviceLatency latency)
    {
        await _midi.SaveLatencyAsync(latency);
        ShowSettings();
        ShowResult();
    }

    private void ShowSettings()
    {
        _filling = true;
        try
        {
            FineTuneMs = _midi.Latency.FineTuneMs;
            InputLatency = _midi.Latency.InputLatencyMs?.ToString("0.#", CultureInfo.CurrentCulture) ?? "";
            InputLatencyHint = _midi.Latency.InputLatencyMs is null
                ? string.Format(CultureInfo.CurrentCulture, InputDefaultFormat, MidiService.DefaultInputLatencyMs)
                : Strings.LatencyInputOwn;
        }
        finally
        {
            _filling = false;
        }
        OutputLatencyText = string.Format(CultureInfo.CurrentCulture, MsFormat, _audio.OutputLatencyMs);
        var output = _audio.OutputLatencyMs;
        var input = _midi.InputLatencyMs;
        var fine = _midi.Latency.FineTuneMs;
        TotalText = string.Format(CultureInfo.CurrentCulture, TotalFormat, Ms(-output - input + fine), Ms(-output), Ms(-input), Ms(fine));
    }

    private void ShowResult()
    {
        var c = _calibration;
        ValidText = string.Format(CultureInfo.CurrentCulture, ValidFormat, c.Valid.Count, c.Measured);
        var dots = c.Valid.Select((t, i) => new PlotDot(X(t.OffsetMs) - 5, 8 + i % 6 * 12)).ToList();
        Dots = dots;
        if (c.MeanMs is not { } mean)
        {
            MeanText = "—";
            MeanHint = "";
            SpreadText = "—";
            SplitText = "";
            PlayerMs = null;
            MeanLeft = -100;
            MeanLabel = "";
            return;
        }
        MeanText = Ms(mean);
        MeanHint = mean >= 0 ? Strings.LatencyArriveLate : Strings.LatencyArriveEarly;
        MeanLeft = X(mean);
        MeanLabel = string.Format(CultureInfo.CurrentCulture, MeanLabelFormat, Ms(mean));
        SpreadText = c.SpreadMs is { } sd
            ? string.Format(CultureInfo.CurrentCulture, MsFormat, sd) + (c.IsConsistent ? " · " + Strings.LatencyConsistent : " · " + Strings.LatencyUneven)
            : "—";
        var (hardware, player) = c.Split(_audio.OutputLatencyMs, _midi.InputLatencyMs)!.Value;
        PlayerMs = player;
        SplitText = string.Format(CultureInfo.CurrentCulture, SplitFormat, Ms(mean), Ms(hardware), Ms(player),
            player >= 0 ? Strings.LatencyYouLate : Strings.LatencyYouEarly);
    }

    private static double X(double offsetMs) => (Math.Clamp(offsetMs, -PlotRangeMs, PlotRangeMs) + PlotRangeMs) / (2 * PlotRangeMs) * PlotWidth;

    private static string Ms(double ms) => string.Format(CultureInfo.CurrentCulture, SignedFormat, ms);

    /// <summary>Empty 4/4 bars at the test's tempo: the metronome is all that plays.</summary>
    private static Song ClickSong(LatencyCalibration calibration) => new()
    {
        Metadata = new SongMetadata(Strings.LatencyTitle),
        InitialTempoBpm = calibration.Bpm,
        Measures = Enumerable.Range(0, calibration.Clicks / 4).Select(_ => new Measure()).ToList(),
    };
}
