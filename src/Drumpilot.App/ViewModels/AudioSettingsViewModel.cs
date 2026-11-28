using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Audio;

namespace Drumpilot.App.ViewModels;

/// <summary>A choice in one of the audio combo boxes: the value and how it is shown.</summary>
public sealed record AudioOption(int Value, string Label);

/// <summary>
/// The "Audio output (ASIO)" card of mockup 08 (#18): driver, sample rate, buffer, output channels, reported latency and a test tone.
/// A driver is only opened once the user chose it (opening ASIO4ALL takes the Windows sound devices for a moment).
/// </summary>
public sealed partial class AudioSettingsViewModel(SettingsStore store, IAudioOutput output) : ObservableObject
{
    private static readonly CompositeFormat LatencyFormat = CompositeFormat.Parse(Strings.AudioReportedLatency);
    private static readonly CompositeFormat BufferFormat = CompositeFormat.Parse(Strings.AudioBufferFormat);
    private static readonly CompositeFormat PairFormat = CompositeFormat.Parse(Strings.AudioChannelPair);
    private static readonly CompositeFormat SingleFormat = CompositeFormat.Parse(Strings.AudioChannelSingle);
    private static readonly CompositeFormat OpenFailedFormat = CompositeFormat.Parse(Strings.AudioOpenFailed);
    private static readonly CompositeFormat NoOutputsFormat = CompositeFormat.Parse(Strings.AudioNoOutputs);
    private static readonly CompositeFormat InitFailedFormat = CompositeFormat.Parse(Strings.AudioInitFailed);

    private AsioDriverInfo? _info;
    private bool _populating;
    private int _busy;
    private int _version; // a newer request makes older results stale

    public IReadOnlyList<string> Drivers { get; private set; } = [];

    [ObservableProperty]
    private string? _selectedDriver;

    [ObservableProperty]
    private IReadOnlyList<AudioOption> _sampleRates = [];

    [ObservableProperty]
    private AudioOption? _selectedSampleRate;

    [ObservableProperty]
    private IReadOnlyList<AudioOption> _bufferSizes = [];

    [ObservableProperty]
    private AudioOption? _selectedBufferSize;

    [ObservableProperty]
    private IReadOnlyList<AudioOption> _outputChannels = [];

    [ObservableProperty]
    private AudioOption? _selectedOutputChannels;

    /// <summary>"Reported output latency 5.8 ms", a hint, or what went wrong.</summary>
    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private bool _hasError;

    /// <summary>The driver is open with the current settings, so the tone can play.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestToneCommand))]
    private bool _isReady;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestToneCommand))]
    private bool _isBusy;

    public bool IsLoaded { get; private set; }

    /// <summary>Reads the installed drivers and reopens the saved one; called when the Audio tab is first shown.</summary>
    public async Task LoadAsync()
    {
        IsLoaded = true;
        Drivers = output.GetDriverNames();
        OnPropertyChanged(nameof(Drivers));
        // The saved output, else the Windows default (#107), which is used anyway when nothing is chosen.
        var saved = store.Load().Audio.Driver ?? AudioOutputSettings.WindowsDefault;
        if (Drivers.Contains(saved))
            SelectedDriver = saved; // probes
        else
            ShowHint();
        await WhenIdleAsync();
    }

    /// <summary>Completes when no driver request is running (tests, dev bridge).</summary>
    public async Task WhenIdleAsync()
    {
        while (_busy > 0)
            await Task.Delay(10);
    }

    partial void OnSelectedDriverChanged(string? value)
    {
        _info = null;
        IsReady = false;
        if (value is not null)
            _ = ProbeAsync(value);
    }

    partial void OnSelectedSampleRateChanged(AudioOption? value)
    {
        if (_populating || value is null)
            return;
        Populate(() => SetBufferSizes(value.Value, SelectedBufferSize?.Value));
        _ = ApplyAsync();
    }

    partial void OnSelectedBufferSizeChanged(AudioOption? value)
    {
        if (!_populating && value is not null)
            _ = ApplyAsync();
    }

    partial void OnSelectedOutputChannelsChanged(AudioOption? value)
    {
        if (!_populating && value is not null)
            _ = ApplyAsync();
    }

    private async Task ProbeAsync(string driver)
    {
        var version = ++_version;
        using var busy = EnterBusy();
        Status = Strings.AudioChecking;
        HasError = false;
        try
        {
            var info = await output.ProbeAsync(driver);
            if (version != _version)
                return;
            _info = info;
            var saved = store.Load().Audio;
            var same = saved.Driver == driver;
            var rate = Pick(info.SampleRates, same ? saved.SampleRate : null, AudioOutputSettings.DefaultSampleRate, info.CurrentSampleRate);
            Populate(() =>
            {
                SampleRates = info.SampleRates.Select(r => new AudioOption(r, RateLabel(r))).ToList();
                SelectedSampleRate = SampleRates.First(o => o.Value == rate);
                SetBufferSizes(rate, same ? saved.BufferSize : null);
                OutputChannels = info.ChannelPairs.Select(c => new AudioOption(c, PairLabel(c, info.OutputChannels))).ToList();
                SelectedOutputChannels = OutputChannels.FirstOrDefault(o => same && o.Value == saved.FirstChannel) ?? OutputChannels[0];
            });
        }
        catch (AudioOutputException e)
        {
            if (version == _version)
                ShowError(e);
            return;
        }
        await ApplyAsync();
    }

    // Saves the choice and lets the driver report what it runs at.
    private async Task ApplyAsync()
    {
        if (Current() is not { } settings)
            return;
        store.Save(store.Load() with { Audio = settings });
        var version = ++_version;
        using var busy = EnterBusy();
        try
        {
            var status = await output.CheckAsync(settings);
            if (version == _version)
                ShowStatus(status);
        }
        catch (AudioOutputException e)
        {
            if (version == _version)
                ShowError(e);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPlayTestTone))]
    private async Task TestToneAsync()
    {
        if (Current() is not { } settings)
            return;
        var version = ++_version;
        using var busy = EnterBusy();
        try
        {
            var status = await output.PlayTestToneAsync(settings);
            if (version == _version)
                ShowStatus(status);
        }
        catch (AudioOutputException e)
        {
            if (version == _version)
                ShowError(e);
        }
    }

    private bool CanPlayTestTone() => IsReady && !IsBusy;

    private AudioOutputSettings? Current() =>
        SelectedDriver is { } driver && SelectedSampleRate is { } rate && SelectedBufferSize is { } buffer && SelectedOutputChannels is { } channels
            ? new AudioOutputSettings { Driver = driver, SampleRate = rate.Value, BufferSize = buffer.Value, FirstChannel = channels.Value }
            : null;

    private void ShowHint()
    {
        Status = Drivers.Count == 0 ? Strings.AudioNoDrivers : Strings.AudioChooseDriver;
        HasError = Drivers.Count == 0;
    }

    private void ShowStatus(AudioOutputStatus status)
    {
        Status = string.Format(CultureInfo.CurrentCulture, LatencyFormat, status.OutputLatencyMs);
        HasError = false;
        IsReady = true;
    }

    private void ShowError(AudioOutputException e)
    {
        var format = e.Error switch
        {
            AudioOutputError.OpenFailed => OpenFailedFormat,
            AudioOutputError.NoOutputs => NoOutputsFormat,
            _ => InitFailedFormat,
        };
        Status = string.Format(CultureInfo.CurrentCulture, format, e.Driver, e.Detail);
        HasError = true;
        IsReady = false;
    }

    private static int Pick(IReadOnlyList<int> values, int? saved, int preferred, int fallback) =>
        saved is { } s && values.Contains(s) ? s : values.Contains(preferred) ? preferred : fallback;

    // The buffer list is rebuilt with every rate (its labels show milliseconds); the selection keeps its size. The list is set first,
    // so the combo box knows the item it is asked to select.
    private void SetBufferSizes(int rate, int? keep)
    {
        var info = _info!;
        BufferSizes = info.BufferSizes.Select(b => new AudioOption(b, string.Format(CultureInfo.CurrentCulture, BufferFormat, b, 1000.0 * b / rate))).ToList();
        var size = Pick(info.BufferSizes, keep, AudioOutputSettings.DefaultBufferSize, info.PreferredBufferSize);
        SelectedBufferSize = BufferSizes.First(o => o.Value == size);
    }

    /// <summary>"48 000 Hz" as in the mockup.</summary>
    public static string RateLabel(int rate) =>
        rate.ToString("#,0", new NumberFormatInfo { NumberGroupSeparator = " " }) + " Hz";

    private static string PairLabel(int first, int outputs) => first + 1 < outputs
        ? string.Format(CultureInfo.CurrentCulture, PairFormat, first + 1, first + 2)
        : string.Format(CultureInfo.CurrentCulture, SingleFormat, first + 1);

    private void Populate(Action fill)
    {
        _populating = true;
        try
        {
            fill();
        }
        finally
        {
            _populating = false;
        }
    }

    private BusyScope EnterBusy() => new(this);

    private void SetBusy(int delta)
    {
        _busy += delta;
        IsBusy = _busy > 0;
    }

    private readonly struct BusyScope : IDisposable
    {
        private readonly AudioSettingsViewModel _owner;

        public BusyScope(AudioSettingsViewModel owner)
        {
            _owner = owner;
            owner.SetBusy(1);
        }

        public void Dispose() => _owner.SetBusy(-1);
    }
}
