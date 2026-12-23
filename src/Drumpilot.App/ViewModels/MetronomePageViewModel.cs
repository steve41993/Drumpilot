using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.App.ViewModels;

/// <summary>A beat of the bar on the metronome page: lit while it sounds; the first is the accent.</summary>
public sealed partial class MetronomeBeat(int number, bool accent) : ObservableObject
{
    public int Number { get; } = number;

    public bool IsAccent { get; } = accent;

    [ObservableProperty]
    private bool _isLit;
}

/// <summary>
/// The free-play metronome (#148): no song needed. A silent, empty bar of the chosen metre loops on the audio clock with the
/// metronome's sounds (the same engine as the play view), so the click is as steady as there. BPM counts the bar's beat note (6/8 at
/// 120: 120 eighths a minute). Settings are remembered; a song that starts playing ends it.
/// </summary>
public sealed partial class MetronomePageViewModel : PageViewModel
{
    public const int MinBpm = 20, MaxBpm = 300;

    private readonly AudioService _audio;
    private readonly SettingsStore _store;
    private readonly List<long> _taps = [];
    private Song? _song;
    private bool _seenPlaying;
    private bool _loading;

    public MetronomePageViewModel(AudioService audio, SettingsStore store, CommandRegistry? commands = null) : base(Strings.MetronomeTitle, CommandScope.Metronome)
    {
        _audio = audio;
        _store = store;
        var saved = store.Load().FreeMetronome;
        _loading = true;
        Bpm = saved.Bpm;
        Numerator = saved.Numerator;
        Denominator = saved.Denominator;
        SelectedSubdivision = Subdivisions.FirstOrDefault(s => s.Value == saved.Subdivision) ?? Subdivisions[0];
        Accent = saved.Accent;
        _loading = false;
        Beats = BuildBeats();
        if (commands is not null)
        {
            ToggleTip = commands.Register("metronome.toggle", Strings.MetronomeStartStop, "Space", CommandScope.Metronome, Toggle).TitleWithGesture;
            TapTip = commands.Register("metronome.tap", Strings.MetronomeTap, "T", CommandScope.Metronome, Tap).TitleWithGesture;
            commands.Register("metronome.faster", Strings.MetronomeFaster, ["OemPlus", "Shift+OemPlus", "Add"], CommandScope.Metronome, () => Bpm++);
            commands.Register("metronome.slower", Strings.MetronomeSlower, ["OemMinus", "Subtract"], CommandScope.Metronome, () => Bpm--);
        }
    }

    public string ToggleTip { get; } = Strings.MetronomeStartStop;

    public string TapTip { get; } = Strings.MetronomeTap;

    /// <summary>Clicks of the beat note per minute, 20–300.</summary>
    [ObservableProperty]
    private int _bpm;

    partial void OnBpmChanged(int value)
    {
        if (value is < MinBpm or > MaxBpm)
        {
            Bpm = Math.Clamp(value, MinBpm, MaxBpm);
            return;
        }
        Changed();
    }

    /// <summary>Beats per bar, 1–12.</summary>
    [ObservableProperty]
    private int _numerator;

    partial void OnNumeratorChanged(int value)
    {
        if (value is < 1 or > 12)
        {
            Numerator = Math.Clamp(value, 1, 12);
            return;
        }
        Beats = BuildBeats();
        Changed();
    }

    /// <summary>The beat note: 2, 4, 8 or 16.</summary>
    [ObservableProperty]
    private int _denominator;

    partial void OnDenominatorChanged(int value) => Changed();

    public IReadOnlyList<int> Numerators { get; } = [.. Enumerable.Range(1, 12)];

    public IReadOnlyList<int> Denominators { get; } = [2, 4, 8, 16];

    public IReadOnlyList<Choice<Subdivision>> Subdivisions { get; } =
    [
        new(Subdivision.None, Strings.SubdivisionNone),
        new(Subdivision.Eighths, Strings.SubdivisionEighths),
        new(Subdivision.Triplets, Strings.SubdivisionTriplets),
        new(Subdivision.Sixteenths, Strings.SubdivisionSixteenths),
    ];

    [ObservableProperty]
    private Choice<Subdivision> _selectedSubdivision = null!;

    partial void OnSelectedSubdivisionChanged(Choice<Subdivision> value) => Changed();

    /// <summary>The first beat of the bar sounds with the accent click.</summary>
    [ObservableProperty]
    private bool _accent;

    partial void OnAccentChanged(bool value)
    {
        Beats = BuildBeats();
        Changed();
    }

    [ObservableProperty]
    private IReadOnlyList<MetronomeBeat> _beats = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartStopText))]
    private bool _isRunning;

    public string StartStopText => IsRunning ? Strings.MetronomeStop : Strings.MetronomeStart;

    private List<MetronomeBeat> BuildBeats() => [.. Enumerable.Range(1, Math.Clamp(Numerator, 1, 12)).Select(n => new MetronomeBeat(n, Accent && n == 1))];

    // A setting changed: saved, and a running metronome restarts with it.
    private void Changed()
    {
        if (_loading || SelectedSubdivision is null)
            return;
        _store.Save(_store.Load() with
        {
            FreeMetronome = new FreeMetronomeSettings(Bpm, Numerator, Denominator, SelectedSubdivision.Value, Accent),
        });
        if (IsRunning)
            _ = StartAsync();
    }

    /// <summary>The bar that loops: empty, in the metre, at the tempo (in quarter notes, as the engine counts).</summary>
    internal Song Bar() => new()
    {
        Metadata = new SongMetadata(Strings.MetronomeTitle),
        InitialTempoBpm = Bpm * 4.0 / Denominator,
        Measures = [new Measure { TimeSignature = new TimeSignature(Numerator, Denominator) }],
    };

    // Not an async command: its task lasts as long as the metronome plays, which would disable the button (and Stop) meanwhile.
    [RelayCommand]
    private void Toggle()
    {
        if (IsRunning)
            Stop();
        else
            _ = StartAsync();
    }

    private async Task StartAsync()
    {
        var saved = _store.Load().Metronome;
        var settings = saved with
        {
            Enabled = true,
            Subdivision = SelectedSubdivision.Value,
            CountInBars = 0,
            SpokenCountIn = false,
            AccentSound = Accent ? saved.AccentSound : saved.Sound,
            CustomAccentPath = Accent ? saved.CustomAccentPath : saved.CustomSoundPath,
        };
        _audio.UseMix(null); // the metronome's own volume, not a song's mix
        _audio.MetronomeMuted = false;
        var song = _song = Bar();
        _seenPlaying = false;
        IsRunning = true;
        try
        {
            await _audio.PlayAsync(song, 0, song.Measures[0].Length, loop: true, metronome: settings);
        }
        finally
        {
            if (ReferenceEquals(_song, song))
                Stopped();
        }
    }

    private void Stop()
    {
        _song = null;
        if (_seenPlaying || _audio.IsPlaying || _audio.IsPreparing)
            _audio.Stop();
        Stopped();
    }

    private void Stopped()
    {
        IsRunning = false;
        foreach (var beat in Beats)
            beat.IsLit = false;
    }

    /// <summary>
    /// Called about 30 times a second while the page is shown (the view's timer): lights the beat that sounds, and notices when a song
    /// took the transport over (the metronome is then off).
    /// </summary>
    public void Update()
    {
        if (!IsRunning || _song is not { } song)
            return;
        var ours = _audio.IsPlaying && ReferenceEquals(_audio.Song, song);
        if (ours)
            _seenPlaying = true;
        else if (_seenPlaying)
        {
            _song = null;
            Stopped(); // a song started, or playback stopped elsewhere
            return;
        }
        var position = _audio.HeardPosition();
        var beatTicks = Ticks.PerQuarter * 4.0 / Denominator;
        var beat = (int)Math.Floor(Math.Max(0, position.Tick) % song.Measures[0].Length / beatTicks);
        for (var i = 0; i < Beats.Count; i++)
            Beats[i].IsLit = ours && i == beat;
    }

    /// <summary>Tap tempo: the tempo of the last taps (up to five, within two seconds of each other).</summary>
    public void Tap() => Tap(Stopwatch.GetTimestamp());

    internal void Tap(long timestamp)
    {
        if (_taps.Count > 0 && Stopwatch.GetElapsedTime(_taps[^1], timestamp) > TimeSpan.FromSeconds(2))
            _taps.Clear(); // a pause starts a new count
        _taps.Add(timestamp);
        if (_taps.Count > 5)
            _taps.RemoveAt(0);
        if (_taps.Count < 2)
            return;
        var seconds = Stopwatch.GetElapsedTime(_taps[0], _taps[^1]).TotalSeconds / (_taps.Count - 1);
        Bpm = (int)Math.Clamp(Math.Round(60 / seconds), MinBpm, MaxBpm);
    }

    [RelayCommand]
    private void TapTempo() => Tap();

    [RelayCommand]
    private void Faster() => Bpm++;

    [RelayCommand]
    private void Slower() => Bpm--;
}
