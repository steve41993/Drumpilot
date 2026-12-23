using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.App.Resources;
using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Data;
using Drumpilot.Notation;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.Services;

/// <summary>
/// Plays songs through the audio engine (#20–#23): starts the engine with the saved output, keeps the metronome and the drum
/// synth on its mixer, counts in before the start bar, follows the practice tempo and stops at the end. The engine keeps
/// running between plays, because ASIO drivers need a moment before the first buffer (≈ 2.8 s with ASIO4ALL, #19); the
/// settings page stops it when it opens a driver; with the kit heard through Drumpilot it starts again afterwards (#198).
/// </summary>
/// <summary>A moment of playback: the song position, and during the count-in its beat (1-based) and how far into it.</summary>
public readonly record struct PlaybackPosition(double Tick, int CountInBeat = 0, double CountInPhase = 0)
{
    public bool IsCountingIn => CountInBeat > 0;
}

public sealed partial class AudioService : ObservableObject, IDisposable
{
    /// <summary>Time after the last bar before playback stops, so the last notes can ring.</summary>
    public const double TailSeconds = 0.6;

    private readonly IAudioOutput _output;
    private readonly SettingsStore _store;
    private readonly MetronomeSource _metronome = new();
    private MixerChannel? _metronomeChannel;
    private DrumPlayback? _drums;
    private MixerChannel? _drumsChannel;
    private DrumPlayback? _band; // the other instruments of an imported song (#62), a second synth
    private MixerChannel? _bandChannel;
    private string? _bandSoundFont;
    private readonly HashSet<int> _mutedTracks = [];
    private readonly HashSet<int> _soloTracks = [];
    private string? _drumsSoundFont;
    private (MetronomeSettings Settings, MetronomeSounds Sounds)? _sounds;
    private TempoMap? _tempoMap;
    private CountIn? _countIn;
    private long _countInTick;
    private bool _countInOver = true;
    private (long From, long Until)? _range; // the played range, for switching the loop on and off while playing
    private int _playVersion;

    public AudioService(IAudioOutput output, SettingsStore store)
    {
        _output = output;
        _store = store;
        _ui = SynchronizationContext.Current;
        _output.EngineStopped += (_, _) =>
        {
            _metronomeChannel = null;
            _drumsChannel = null;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => IsPlaying = false);
            RestartForKit();
        };
    }

    private readonly SynchronizationContext? _ui;
    private volatile bool _disposed;

    // #198: the engine ended: the driver asked for a reset (a setting changed in its control panel), it failed, or the Audio tab opened
    // the driver (a check, a probe, the test tone). With the kit heard through Drumpilot it starts again a moment later with the saved
    // output, so the hits (and a VST3 instrument) sound without playing something first. Quick successive stops start it once; a driver
    // that keeps ending right after the restart is given up after a few tries (the next play starts it again).

    /// <summary>The pause before the engine starts again for the kit (#198).</summary>
    internal static readonly TimeSpan RestartDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>A stop this soon after a restart counts as the driver failing again (#198).</summary>
    internal static readonly TimeSpan QuickStop = TimeSpan.FromSeconds(3);

    /// <summary>Restarts in a row that ended quickly before the kit gives up (#198).</summary>
    internal const int MaxQuickRestarts = 5;

    private long _lastRestart;
    private int _quickRestarts;
    private int _restartVersion;

    /// <summary>The engine was started again for the kit (#198), how often.</summary>
    internal int KitRestarts { get; private set; }

    private async void RestartForKit()
    {
        var version = Interlocked.Increment(ref _restartVersion);
        var stopped = Stopwatch.GetTimestamp();
        await Task.Delay(RestartDelay).ConfigureAwait(false);
        if (version != Volatile.Read(ref _restartVersion) || _disposed || !_store.Load().DrumPlayback.KitEnabled)
            return;
        var last = Interlocked.Read(ref _lastRestart);
        var quick = last != 0 && Stopwatch.GetElapsedTime(last, stopped) < QuickStop;
        if (!quick)
            Interlocked.Exchange(ref _quickRestarts, 0);
        else if (Interlocked.Increment(ref _quickRestarts) >= MaxQuickRestarts)
            return;
        void Restart()
        {
            if (_disposed || _output.Engine is not null || version != Volatile.Read(ref _restartVersion))
                return;
            Interlocked.Exchange(ref _lastRestart, Stopwatch.GetTimestamp());
            KitRestarts++;
            _ = EnsureEngineAsync();
        }
        if (_ui is null)
            Restart();
        else
            _ui.Post(_ => Restart(), null);
    }

    public AudioEngine? Engine => _output.Engine;

    /// <summary>What the running output reports (rate, buffer, latency); for the dev tools and latency compensation.</summary>
    public AudioOutputStatus? EngineStatus => _output.EngineStatus;

    /// <summary>Buffers the drum synth could not fill in time (should stay 0).</summary>
    public long DrumUnderruns => _drums?.Underruns ?? 0;

    /// <summary>Playing and still in the count-in (#103).</summary>
    public bool IsCountingIn => IsPlaying && !_countInOver;

    /// <summary>The song that plays (or played last).</summary>
    public Song? Song { get; private set; }

    public Timeline? Timeline { get; private set; }

    [ObservableProperty]
    private bool _isPlaying;

    /// <summary>Why nothing plays (no output chosen, driver error), or null.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>Starting the engine or building sounds (dev bridge idle detection).</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>The metronome channel is silent (mixer, #108); a session state, the settings keep its volume.</summary>
    [ObservableProperty]
    private bool _metronomeMuted;

    /// <summary>Only the drums (and the metronome, which ignores solo) sound (mixer, #108).</summary>
    [ObservableProperty]
    private bool _drumsSolo;

    // #166: every strip of the mixer has a solo, a session state like the drums' (only soloed channels sound; the metronome sounds
    // anyway unless muted, and alone when soloed).

    /// <summary>The metronome alone (#166).</summary>
    [ObservableProperty]
    private bool _metronomeSolo;

    /// <summary>The backing recording, as the mix blends it (#166).</summary>
    [ObservableProperty]
    private bool _backingSolo;

    /// <summary>The band, all its instruments (#166).</summary>
    [ObservableProperty]
    private bool _bandSolo;

    /// <summary>The recording's own drums soloed (#166), their channel.</summary>
    [ObservableProperty]
    private bool _backingDrumsSolo;

    partial void OnMetronomeSoloChanged(bool value) => ApplySolos();

    partial void OnBackingSoloChanged(bool value) => ApplySolos();

    partial void OnBandSoloChanged(bool value) => ApplySolos();

    partial void OnBackingDrumsSoloChanged(bool value) => ApplySolos();

    private void ApplySolos()
    {
        if (_metronomeChannel is { } click)
            click.Solo = MetronomeSolo;
        DrumPlaybackSettingsChanged(_store.Load().DrumPlayback);
    }

    private bool _backingDrumsMuted; // without a song mix (a song outside the library)

    /// <summary>The recording's own drums are muted (#166): of the song's mix, else for the session.</summary>
    public bool BackingDrumsMuted
    {
        get => Mix?.BackingDrumsMuted ?? _backingDrumsMuted;
        set
        {
            if (Mix is { } mix)
                ChangeMix(mix with { BackingDrumsMuted = value });
            else
            {
                _backingDrumsMuted = value;
                UpdateBacking();
            }
        }
    }

    /// <summary>
    /// A Perform run (#40): the notated drums are silent, the player plays them. Everything else follows the song's mix as the mixer
    /// shows it (#167). Set for the run only, so the editor and the settings preview keep their own sound.
    /// </summary>
    [ObservableProperty]
    private bool _drumsSilent;

    partial void OnDrumsSilentChanged(bool value) => DrumPlaybackSettingsChanged(_store.Load().DrumPlayback);

    /// <summary>
    /// #209: the play view is open: the notated drums follow the song's mix, else "Play the notated drums" (off by default: you play
    /// them). Elsewhere (the editor, the previews, the alignment) they play, unless muted there for the session (<see cref="OtherDrumsMuted"/>).
    /// </summary>
    [ObservableProperty]
    private bool _isPracticing;

    partial void OnIsPracticingChanged(bool value) => DrumPlaybackSettingsChanged(_store.Load().DrumPlayback);

    /// <summary>#209: the Drums strip's mute outside the play view (the editor's mixer), for this session.</summary>
    [ObservableProperty]
    private bool _otherDrumsMuted;

    partial void OnOtherDrumsMutedChanged(bool value) => DrumPlaybackSettingsChanged(_store.Load().DrumPlayback);

    /// <summary>The notated drums are muted where the sound is now (#209), as the mixer's Drums strip shows it.</summary>
    public bool DrumsMuted => DrumsMutedBy(_store.Load().DrumPlayback);

    private bool DrumsMutedBy(DrumPlaybackSettings settings) => IsPracticing ? Mix?.Drums.Muted ?? !settings.Enabled : OtherDrumsMuted;

    partial void OnMetronomeMutedChanged(bool value)
    {
        if (_metronomeChannel is { } channel)
            channel.Muted = value;
        if (Mix is { } mix && mix.Metronome.Muted != value)
            ChangeMix(mix with { Metronome = mix.Metronome with { Muted = value } });
    }

    /// <summary>
    /// The mix of the library song in the play view (#66): while set, the channels and the band's instruments follow it instead of
    /// the default volumes of the settings, and every change is reported (<see cref="MixChanged"/>) to be saved with the song.
    /// </summary>
    public SongMix? Mix { get; private set; }

    /// <summary>The mix was changed in the mixer.</summary>
    public event EventHandler<SongMix>? MixChanged;

    /// <summary>The mix of the default volumes: what a song without its own mix starts from.</summary>
    public SongMix DefaultMix()
    {
        var settings = _store.Load();
        var (drums, click) = (settings.DrumPlayback, settings.Metronome);
        return new SongMix
        {
            Metronome = new ChannelMix(click.Volume, MetronomeMuted),
            Drums = new ChannelMix(drums.Volume, !drums.Enabled),
            Band = new ChannelMix(drums.BandVolume, !drums.BandEnabled),
            Backing = new ChannelMix(drums.BackingVolume, !drums.BackingEnabled),
        };
    }

    /// <summary>Uses a song's mix (null: the default volumes again, for songs outside the library).</summary>
    public void UseMix(SongMix? mix)
    {
        Mix = mix;
        if (mix is not null)
            MetronomeMuted = mix.Metronome.Muted;
        ApplyMix();
    }

    /// <summary>A change in the mixer: heard at once and reported to be saved.</summary>
    public void ChangeMix(SongMix mix)
    {
        if (Mix is null)
            return;
        var bandChanged = !mix.Tracks.SequenceEqual(Mix.Tracks);
        Mix = mix;
        if (bandChanged)
            LoadBand();
        ApplyChannels();
        OnPropertyChanged(nameof(Mix));
        MixChanged?.Invoke(this, mix);
    }

    private void ApplyMix()
    {
        LoadBand();
        ApplyChannels();
        OnPropertyChanged(nameof(Mix));
    }

    private void ApplyChannels()
    {
        var settings = _store.Load();
        if (_metronomeChannel is { } click)
            click.Volume = (float)(Mix?.Metronome.Volume ?? settings.Metronome.Volume);
        DrumPlaybackSettingsChanged(settings.DrumPlayback);
    }

    /// <summary>An instrument's volume 0–1 (#66): of the song's mix, else full.</summary>
    public double TrackVolume(int track) => Mix?.Track(track).Volume ?? 1;

    public void SetTrackVolume(int track, double volume)
    {
        if (Mix is { } mix)
            ChangeMix(mix.WithTrack(track, mix.Track(track) with { Volume = Math.Clamp(volume, 0, 1) }));
    }

    partial void OnDrumsSoloChanged(bool value)
    {
        if (_drumsChannel is { } channel)
            channel.Solo = value;
    }

    /// <summary>Gap click (#44): the played bars whose clicks are silent (the play view writes the next bar's entry ahead) and the
    /// beats that click (bit n − 1 = beat n; 0 = all). Null and 0 switch it off.</summary>
    public void SetGapClick(bool[]? silentBars, int beatMask)
    {
        _metronome.SilentBars = silentBars;
        _metronome.BeatMask = beatMask;
    }

    public bool[]? GapSilentBars => _metronome.SilentBars;

    public int GapBeatMask => _metronome.BeatMask;

    /// <summary>Practice tempo relative to the song's (0.8 = 80 %). Applies at once to playback and metronome (#22).</summary>
    [ObservableProperty]
    private double _tempoFactor = 1.0;

    /// <summary>The engine with the saved output; null (and <see cref="Error"/>) if there is none.</summary>
    public async Task<AudioEngine?> EnsureEngineAsync()
    {
        if (_output.Engine is { } running)
            return Attach(running);
        var settings = _store.Load().Audio;
        // Without a chosen output the Windows default device plays (#107): nothing needs setting up.
        if (settings.Driver is null)
            settings = settings with { Driver = AudioOutputSettings.WindowsDefault, SampleRate = 0, BufferSize = 0 };
        Busy(1);
        try
        {
            var engine = await _output.StartEngineAsync(settings);
            Error = null;
            return Attach(engine);
        }
        catch (AudioOutputException e)
        {
            Error = e.Detail is null ? e.Driver : $"{e.Driver}: {e.Detail}";
            return null;
        }
        finally
        {
            Busy(-1);
        }
    }

    // Several things can be under way at once (an output starting, a recording decoded): busy until the last one is done.
    private int _busy;

    private void Busy(int change) => IsBusy = Interlocked.Add(ref _busy, change) > 0;

    /// <summary>Plays the whole song from its count-in to its end (settings preview).</summary>
    public Task<bool> PlayAsync(Song song) => PlayAsync(song, 0, null);

    /// <summary>
    /// Plays <paramref name="song"/> from <paramref name="fromTick"/> (with the count-in bars before it) until
    /// <paramref name="untilTick"/> or the song's end; with <paramref name="loop"/> that range repeats until stopped (#23).
    /// <paramref name="metronome"/> replaces the saved metronome settings for this playback (the latency test's plain clicks, #28).
    /// Starts once everything that is heard is ready (<see cref="PrepareAsync"/>, #234). Completes when playback ends or is stopped: true
    /// when it was played to the end, false when it was stopped, cancelled before it began, or the output ended or did not start.
    /// </summary>
    public async Task<bool> PlayAsync(Song song, long fromTick, long? untilTick, bool loop = false, MetronomeSettings? metronome = null)
    {
        var version = Begin();
        var settings = metronome ?? _store.Load().Metronome;
        if (await ReadyAsync(song, version, settings) is not var (engine, sounds))
            return false;
        _skipPreparing = false;
        var transport = engine.Transport;
        transport.Stop();
        Load(song);
        // The count-in is a pre-roll of its own at the start bar's tempo and metre (#103); the song starts at the start bar,
        // so the drums stay silent until there and the cursor waits on it.
        var startFrame = transport.FrameAtTick(fromTick);
        _countIn = MetronomeTrack.BuildCountIn(settings.CountInBars, SignatureAt(fromTick), _tempoMap!.TempoAt(fromTick), startFrame,
            engine.SampleRate, settings.SpokenCountIn);
        _countInTick = fromTick;
        _countInOver = _countIn.Clicks.Length == 0;
        _metronome.Program = Program(settings, sounds);
        _drums?.SetSilentUntil(_countInOver ? long.MinValue : startFrame, restart: true);
        _kitTrack.SilentUntil = _countInOver ? long.MinValue : startFrame;
        transport.Seek(_countIn.StartFrame);
        var endTick = untilTick ?? Timeline!.TotalTicks;
        _range = (fromTick, endTick);
        IsLooping = loop;
        transport.SetLoop(loop ? fromTick : null, loop ? endTick : null);
        transport.Play();
        StartMeasuring(engine); // #206: the numbers of this play
        IsPlaying = true;
        Starts++;
        var tail = untilTick is null ? (long)(TailSeconds * engine.SampleRate) : 0;
        // The audio clock is the timeline; this loop only notices the end (the UI never measures time itself, ADR-0005).
        while (IsPlaying && version == _playVersion && _output.Engine == engine && (IsLooping || transport.Position < transport.FrameAtTick(endTick) + tail))
        {
            if (!_countInOver && transport.Position >= startFrame)
            {
                _countInOver = true;
                _drums?.SetSilentUntil(long.MinValue, restart: false); // seeks back into earlier bars play their drums again
                _kitTrack.SilentUntil = long.MinValue;
            }
            await Task.Delay(15);
        }
        if (version != _playVersion)
            return false;
        var ended = IsPlaying && _output.Engine == engine; // else the output ended (a driver reset, the device unplugged)
        Stop();
        return ended;
    }

    /// <summary>Whether the played range repeats; switching it while playing takes effect at once (#23).</summary>
    [ObservableProperty]
    private bool _isLooping;

    partial void OnIsLoopingChanged(bool value)
    {
        if (IsPlaying && _range is { } range)
            Engine?.Transport.SetLoop(value ? range.From : null, value ? range.Until : null);
    }

    /// <summary>
    /// Waits until the output has been quiet for <paramref name="quietFor"/>, but no longer than <paramref name="atMost"/> (#227): work
    /// that makes much garbage (the summary at the end of a run) starts once the last cymbal has faded, so the garbage collector's
    /// pause of the audio thread falls into silence. Returns at once without an engine.
    /// </summary>
    public async Task WhenQuietAsync(TimeSpan quietFor, TimeSpan atMost)
    {
        var waited = Stopwatch.StartNew();
        while (Engine is { } engine && engine.QuietFor < quietFor && waited.Elapsed < atMost)
            await Task.Delay(20);
    }

    /// <summary>Jumps while playing (e.g. to the previous bar); no count-in.</summary>
    public void Seek(long tick) => Engine?.Transport.SeekToTick(tick);

    public void Stop()
    {
        Begin();
        _skipPreparing = false;
        _output.Engine?.Transport.Stop();
        IsPlaying = false;
    }

    /// <summary>
    /// Where the music is that the player hears now: the transport position mapped from the audio clock at this moment minus the
    /// output latency, so a cursor moves smoothly at display rate and matches the sound (ADR-0005). During the count-in (#103) the
    /// position stays on the start bar and the count-in beat is reported.
    /// </summary>
    public PlaybackPosition HeardPosition()
    {
        if (Engine is not { } engine)
            return new PlaybackPosition(0);
        var transport = engine.Transport;
        double frame = transport.Position;
        if (transport.IsPlaying && engine.Buffers >= 2)
            frame = Math.Min(engine.SongFrameAt(Stopwatch.GetTimestamp()), transport.Position) - (_output.EngineStatus?.OutputLatencySamples ?? 0);
        if (IsPlaying && !_countInOver && _countIn?.BeatAt(frame) is { } beat)
            return new PlaybackPosition(_countInTick, beat.Beat, beat.Phase);
        if (IsPlaying && !_countInOver && _countIn is { } countIn && frame < countIn.StartFrame)
            return new PlaybackPosition(_countInTick, 1, 0); // the first buffers before the count-in is heard
        return new PlaybackPosition(transport.ToTicks(frame));
    }

    public double HeardTick() => HeardPosition().Tick;

    /// <summary>The output latency the driver reports, in ms (0 without an engine).</summary>
    public double OutputLatencyMs => Engine is { } engine && _output.EngineStatus is { } status ? 1000.0 * status.OutputLatencySamples / engine.SampleRate : 0;

    /// <summary>The engine's song position in ms at <paramref name="qpc"/> (what was being written, before any latency), or null.</summary>
    public double? SongMsAt(long qpc) => Engine is { } engine ? engine.SongSecondsAt(qpc) * 1000 : null;

    /// <summary>
    /// Song time in ms of a MIDI message that arrived at <paramref name="qpc"/>, as the player meant it (#28): the engine position at
    /// that moment minus the output latency (what they heard) minus <paramref name="inputLatencyMs"/> (the hit happened before the
    /// message arrived), plus the manual <paramref name="fineTuneMs"/>. Null without an engine.
    /// </summary>
    public double? HitMs(long qpc, double inputLatencyMs, double fineTuneMs = 0) =>
        Engine is { } engine ? engine.SongSecondsAt(qpc) * 1000 - OutputLatencyMs - inputLatencyMs + fineTuneMs : null;

    /// <summary>The song tick of a MIDI message that arrived at <paramref name="qpc"/> (<see cref="HitMs"/> on the playing tempo map, #72).</summary>
    public double? HitTick(long qpc, double inputLatencyMs, double fineTuneMs = 0) =>
        Engine is { } engine && HitMs(qpc, inputLatencyMs, fineTuneMs) is { } ms ? engine.Transport.ToTicks(ms / 1000 * engine.SampleRate) : null;

    /// <summary>The saved metronome settings (the editor's recording turns the click on, #72).</summary>
    public MetronomeSettings SavedMetronome => _store.Load().Metronome;

    /// <summary>The inverse of <see cref="HitMs"/>: when a MIDI message has to arrive to be heard at <paramref name="hitMs"/> (simulated hits, #91).</summary>
    public long? QpcForHitMs(double hitMs, double inputLatencyMs, double fineTuneMs = 0) =>
        Engine is { } engine ? engine.QpcAtSongFrame((hitMs + OutputLatencyMs + inputLatencyMs - fineTuneMs) / 1000 * engine.SampleRate) : null;

    /// <summary>New metronome settings: the volume applies at once, the clicks and sounds as soon as they are built.</summary>
    public async void MetronomeSettingsChanged(MetronomeSettings settings)
    {
        if (_metronomeChannel is { } channel)
            channel.Volume = (float)(Mix?.Metronome.Volume ?? settings.Volume);
        if (Timeline is null || Engine is not { } engine)
            return;
        var sounds = await SoundsAsync(settings, engine.SampleRate);
        _metronome.Program = Program(settings, sounds);
    }

    /// <summary>On/off and volume apply at once; another SoundFont at the next play.</summary>
    public void DrumPlaybackSettingsChanged(DrumPlaybackSettings settings)
    {
        if (_drumsChannel is { } channel)
        {
            // #200: one plug-in instance for the song and the kit: the Drums volume is the Kit volume.
            channel.Volume = settings.SharesPlugin() ? settings.KitVolume : (float)(Mix?.Drums.Volume ?? settings.Volume);
            channel.Muted = DrumsMutedBy(settings) || DrumsSilent;
            channel.Solo = DrumsSolo;
        }
        if (_bandChannel is { } band)
        {
            band.Volume = (float)(Mix?.Band.Volume ?? settings.BandVolume);
            band.Muted = Mix?.Band.Muted ?? !settings.BandEnabled; // as the mixer shows it, in Perform too (#167)
            band.Solo = BandSolo || _soloTracks.Count > 0;
        }
        UpdateBacking();
        UpdateKitChannel(settings);
    }

    private BackingTrack? _backing;
    private MixerChannel? _backingChannel;
    private Song? _backingSong;

    /// <summary>The song the backing track belongs to (dev tools).</summary>
    internal Song? BackingSong => _backingSong;
    private (string Path, string? Drumless, int Rate, BackingTrack Track)? _decoded;

    /// <summary>The editor's switch (#158): which part of the recording plays; <see cref="BackingPart.Mix"/> = the song mix's level.</summary>
    public BackingPart BackingPart
    {
        get;
        set
        {
            field = value;
            OnPropertyChanged(); // the mixer shows when the editor's switch sets the recording's drums
            UpdateBacking();
        }
    }

    /// <summary>The backing track of the song that plays (#63); null without one.</summary>
    public BackingTrack? Backing => _backing;

    /// <summary>Why the backing track does not play (it cannot be decoded); empty when it does.</summary>
    [ObservableProperty]
    private string _backingError = "";

    /// <summary>
    /// The song's backing track (#63): decoded in the background at the engine's rate (the last one is kept, so opening the song
    /// again is quick), played only with <paramref name="song"/>; null removes it.
    /// </summary>
    /// <param name="drumlessPath">The recording's drumless version (#157), blended in by the mix's drum level; null = none.</param>
    public async Task SetBackingAsync(string? path, Song? song, double offsetMs, string? drumlessPath = null)
    {
        await (_backingLoad = SetBackingCoreAsync(path, song, offsetMs, drumlessPath));
        await _stretch; // begun by the load, a step of its own for who waits to play (#234)
    }

    private int _backingVersion; // the latest backing track set: an older one still loading does not replace it (#234)

    private async Task SetBackingCoreAsync(string? path, Song? song, double offsetMs, string? drumlessPath)
    {
        var version = ++_backingVersion;
        _backingSong = song;
        BackingError = "";
        // The track before does not play with this song while its own is being decoded.
        if (_backing is not null && !(_decoded is { } kept && ReferenceEquals(kept.Track, _backing) && kept.Path == path && kept.Drumless == drumlessPath))
            ShowBacking(null);
        if (path is null)
        {
            ShowBacking(null);
            return;
        }
        var started = await EnsureEngineAsync();
        if (version != _backingVersion)
            return;
        if (started is not { } engine)
        {
            ShowBacking(null);
            return;
        }
        BackingTrack track;
        if (_decoded is { } cached && cached.Path == path && cached.Drumless == drumlessPath && cached.Rate == engine.SampleRate)
            track = cached.Track;
        else
        {
            Busy(1);
            try
            {
                track = await Task.Run(() => OperatingSystem.IsWindows() ? BackingTrack.Decode(path, engine.SampleRate, drumlessPath) : throw new InvalidDataException("Windows only"));
                if (version != _backingVersion)
                    return; // another song was opened meanwhile
                _decoded = (path, drumlessPath, engine.SampleRate, track);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                if (version != _backingVersion)
                    return;
                BackingError = e.Message;
                ShowBacking(null);
                return;
            }
            finally
            {
                Busy(-1);
            }
        }
        track.OffsetMs = offsetMs;
        ShowBacking(track);
        _ = PrepareStretchAsync();
    }

    private CancellationTokenSource? _stretching;
    private readonly List<(BackingTrack Track, double Factor, float[] Samples, float[]? Drumless)> _stretched = [];
    private bool _stretchSkipped; // #190: not heard at this tempo, so not stretched yet
    private bool _drumlessSkipped; // #190: stretched without the drumless version, which nothing needed

    /// <summary>A stretched copy of the backing track for the practice tempo is being made (#65): it is silent meanwhile.</summary>
    [ObservableProperty]
    private bool _backingPreparing;

    /// <summary>How far the stretched copy is (#190), 0–1, while <see cref="BackingPreparing"/>.</summary>
    [ObservableProperty]
    private double _backingProgress;

    /// <summary>
    /// #65: the backing track follows the practice tempo without changing its pitch. A copy stretched to the tempo is made in the
    /// background (SoundTouch on every core, about a second for a 4-minute song, #190) and swapped in; the last few tempi are kept,
    /// so the tempo trainer's steps and going back to a tempo are quick. At 100 % the file plays as it is. A backing track that is
    /// not heard (muted, at volume 0, or another channel soloed) is not stretched until it is (#190), and its drumless version only
    /// when the drum level or the recording's drums need it.
    /// </summary>
    public Task PrepareStretchAsync() => _stretch = PrepareStretchCoreAsync();

    private Task _stretch = Task.CompletedTask;

    // A channel is heard: not muted, not at volume 0, and not silenced by a solo elsewhere.
    private bool Heard(MixerChannel? channel) =>
        channel is not null && !channel.Muted && channel.Volume > 0
        && (channel.Solo || channel.IgnoresSolo || Engine?.Mixer.Channels.Any(c => c.Solo) != true);

    // The recording is heard through the backing channel or, by its drums alone, the recording's drums channel (#166). Before the
    // engine has the channels, the song's mix or the settings say.
    private bool BackingHeard()
    {
        if (_backingChannel is null)
        {
            var settings = _store.Load().DrumPlayback;
            return !(Mix?.Backing.Muted ?? !settings.BackingEnabled) && (Mix?.Backing.Volume ?? settings.BackingVolume) > 0;
        }
        return Heard(_backingChannel) || Heard(_backingDrumsChannel);
    }

    // The drumless version is blended in (a drum level below full), plays alone, or makes the recording's drums channel (#157, #166).
    private bool DrumlessNeeded(BackingTrack track) =>
        track.HasDrumless && (track.DrumLevel < 1 || track.DrumsOnly || Heard(_backingDrumsChannel));

    // The mix changed (#190): a stretch skipped while the track was not heard, or a drumless version now needed, is made now.
    private void ResumeStretch()
    {
        if (_backing is not { } track || BackingPreparing || Math.Abs(Math.Round(TempoFactor, 4) - 1) < 1e-6)
            return;
        if (_stretchSkipped && BackingHeard() || _drumlessSkipped && DrumlessNeeded(track))
            _ = PrepareStretchAsync();
    }

    private async Task PrepareStretchCoreAsync()
    {
        if (_backing is not { } track)
            return;
        var factor = Math.Round(TempoFactor, 4);
        _stretching?.Cancel();
        _stretchSkipped = _drumlessSkipped = false;
        if (Math.Abs(factor - 1) < 1e-6)
        {
            track.Use([], 1);
            BackingPreparing = false;
            return;
        }
        var drumless = DrumlessNeeded(track);
        var cached = _stretched.FirstOrDefault(s => ReferenceEquals(s.Track, track) && Math.Abs(s.Factor - factor) < 1e-6);
        if (cached.Samples is not null && (cached.Drumless is not null || !drumless))
        {
            track.Use(cached.Samples, factor, cached.Drumless);
            _drumlessSkipped = track.HasDrumless && cached.Drumless is null;
            BackingPreparing = false;
            return;
        }
        if (!BackingHeard())
        {
            // Not heard: no copy and no wait at the start; silent until it is heard and stretched (ResumeStretch).
            track.Preparing = true;
            _stretchSkipped = true;
            BackingPreparing = false;
            return;
        }
        var cancel = _stretching = new CancellationTokenSource();
        track.Preparing = true;
        BackingProgress = 0;
        BackingPreparing = true;
        try
        {
            // Both copies at once (#157: the drum level blends two aligned copies); the progress is their mean, reported on this thread.
            var done = new double[2];
            var ui = SynchronizationContext.Current;
            var shown = 0; // whole percents reach the UI, not every chunk
            IProgress<double> Part(int index) => new InlineProgress(value =>
            {
                done[index] = value;
                var mean = drumless ? (done[0] + done[1]) / 2 : done[0];
                var percent = (int)(mean * 100);
                if (percent <= Volatile.Read(ref shown) || Interlocked.Exchange(ref shown, percent) >= percent)
                    return;
                if (ui is null)
                    Show(null);
                else
                    ui.Post(Show, null);
                void Show(object? state)
                {
                    if (ReferenceEquals(_stretching, cancel)) // not a late report of a copy no longer wanted
                        BackingProgress = Math.Max(BackingProgress, mean);
                }
            });
            var samplesTask = cached.Samples is { } reuse ? Task.FromResult(reuse)
                : Task.Run(() => track.Stretch(factor, Part(0), cancel.Token), cancel.Token);
            if (cached.Samples is not null)
                done[0] = 1;
            var drumlessTask = drumless ? Task.Run(() => track.StretchDrumless(factor, Part(1), cancel.Token), cancel.Token) : Task.FromResult<float[]?>(null);
            await Task.WhenAll((Task)samplesTask, drumlessTask);
            var (samples, drumlessCopy) = (samplesTask.Result, drumlessTask.Result);
            _stretched.RemoveAll(s => !ReferenceEquals(s.Track, track) || Math.Abs(s.Factor - factor) < 1e-6);
            _stretched.Add((track, factor, samples, drumlessCopy));
            if (_stretched.Count > 3)
                _stretched.RemoveAt(0);
            if (ReferenceEquals(_backing, track) && !cancel.IsCancellationRequested)
            {
                track.Use(samples, factor, drumlessCopy);
                _drumlessSkipped = track.HasDrumless && drumlessCopy is null;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_stretching, cancel))
            {
                BackingPreparing = false;
                BackingProgress = 0;
            }
        }
    }

    // IProgress that reports on the thread it is called from (Progress<T> would post every report to the UI thread).
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Plays <paramref name="track"/> (made in memory, e.g. a drumless file being aligned, #169) with <paramref name="song"/>; null removes it.</summary>
    public void UseBackingTrack(BackingTrack? track, Song? song)
    {
        _backingVersion++;
        _backingSong = song;
        _decoded = null;
        ShowBacking(track);
    }

    /// <summary>The backing track now belongs to <paramref name="song"/> (#64: the alignment makes a new song with every pin).</summary>
    public void RetargetBacking(Song song)
    {
        _backingSong = song;
        UpdateBacking();
    }

    private void ShowBacking(BackingTrack? track)
    {
        if (!ReferenceEquals(track, _backing) && _stretching is { } stretching)
        {
            // The copy of the track that goes is not needed any more.
            stretching.Cancel();
            _stretching = null;
            (BackingPreparing, BackingProgress) = (false, 0);
        }
        _backing = track;
        if (Engine is { } engine)
        {
            if (_backingChannel is not null)
                engine.Mixer.Remove(_backingChannel);
            if (_backingDrumsChannel is not null)
                engine.Mixer.Remove(_backingDrumsChannel);
            _backingChannel = track is null ? null : engine.Mixer.Add("Backing", track);
            _backingDrumsChannel = track is null ? null : engine.Mixer.Add("Rec. drums", track.DrumsPart); // #166: a channel of its own
        }
        UpdateBacking();
        OnPropertyChanged(nameof(Backing));
    }

    // The recording's drums as a channel of their own (#166), next to the rest of the recording: independent volume, mute and solo.
    private MixerChannel? _backingDrumsChannel;

    // The backing track sounds with its song only, and only at the original tempo until it can be stretched (#65).
    private void UpdateBacking()
    {
        if (_backing is { } track)
        {
            track.Silent = !ReferenceEquals(Song, _backingSong);
            // #166: in the song's mix the backing channel plays the recording without its drums and the recording's drums are a channel
            // of their own (both independent); #158: the editor's switch decides alone while transcribing.
            track.DrumLevel = BackingPart switch { BackingPart.Full => 1, BackingPart.Both => 0.5f, _ => 0 };
            track.DrumsOnly = BackingPart == BackingPart.DrumsOnly;
        }
        var settings = _store.Load().DrumPlayback;
        if (_backingChannel is { } channel)
        {
            channel.Volume = (float)(Mix?.Backing.Volume ?? settings.BackingVolume);
            channel.Muted = Mix?.Backing.Muted ?? !settings.BackingEnabled;
            channel.Solo = BackingSolo;
        }
        if (_backingDrumsChannel is { } drums)
        {
            drums.Volume = (float)(Mix?.BackingDrums ?? 0);
            drums.Muted = BackingDrumsMuted || BackingPart != BackingPart.Mix;
            drums.Solo = BackingDrumsSolo;
        }
        ResumeStretch();
    }

    /// <summary>The other instruments of the song that plays (#62); null for a song without them (written in the editor).</summary>
    public Arrangement? Arrangement { get; private set; }

    private Song? _arrangementSong;

    /// <summary>A song's instruments: all of them play, none soloed. They only play with <paramref name="song"/> (the editor plays others).</summary>
    public void SetArrangement(Arrangement? arrangement, Song? song)
    {
        Arrangement = arrangement;
        _arrangementSong = song;
        _mutedTracks.Clear();
        _soloTracks.Clear();
        LoadBand();
        DrumPlaybackSettingsChanged(_store.Load().DrumPlayback);
        OnPropertyChanged(nameof(Arrangement));
    }

    public bool IsTrackMuted(int track) => Mix?.Track(track).Muted ?? _mutedTracks.Contains(track);

    public bool IsTrackSolo(int track) => _soloTracks.Contains(track);

    /// <summary>Mutes an instrument (#62); the band goes on where it is without it.</summary>
    public void SetTrackMuted(int track, bool muted)
    {
        if (Mix is { } mix)
        {
            ChangeMix(mix.WithTrack(track, mix.Track(track) with { Muted = muted }));
            return;
        }
        if (muted ? _mutedTracks.Add(track) : _mutedTracks.Remove(track))
            LoadBand();
    }

    /// <summary>Solos an instrument: only soloed instruments (and soloed channels, and the metronome) sound.</summary>
    public void SetTrackSolo(int track, bool solo)
    {
        if (!(solo ? _soloTracks.Add(track) : _soloTracks.Remove(track)))
            return;
        LoadBand();
        DrumPlaybackSettingsChanged(_store.Load().DrumPlayback);
    }

    // The instruments that sound as one MIDI on the transport's ticks.
    private void LoadBand()
    {
        if (_band is null)
            return;
        if (Arrangement is not { } arrangement || !ReferenceEquals(Song, _arrangementSong) || Timeline is not { } timeline || _tempoMap is not { } map)
        {
            _band.LoadMidi(null, 0, null);
            return;
        }
        var playing = arrangement.Tracks.Select(t => t.Index)
            .Where(i => _soloTracks.Count > 0 ? _soloTracks.Contains(i) : !IsTrackMuted(i)).ToHashSet();
        _band.LoadMidi(arrangement.ToMidi(timeline, map, playing, arrangement.FirstBarOf(Song!), TrackVolume), timeline.TotalTicks, map);
    }

    /// <summary>The song was edited while it plays (#23): the drums and clicks follow at once.</summary>
    public void SongChanged(Song song)
    {
        if (Song is null || Engine is not { } engine)
            return;
        Song = null; // forces a reload
        Load(song);
        if (_sounds is { } cached && cached.Sounds.SampleRate == engine.SampleRate)
            _metronome.Program = Program(_store.Load().Metronome, cached.Sounds);
    }

    partial void OnTempoFactorChanged(double value)
    {
        _ = PrepareStretchAsync(); // #65: the backing track follows the practice tempo
        if (Song is not { } song || Timeline is null)
            return;
        Song = null;
        Load(song);
    }

    private void Load(Song song)
    {
        if (ReferenceEquals(song, Song) && Engine?.Transport.TempoMap == _tempoMap)
            return;
        Song = song;
        Timeline = new Timeline(song);
        _tempoMap = Math.Abs(TempoFactor - 1) < 1e-9 ? Timeline.TempoMap : Timeline.TempoMap.Scaled(TempoFactor);
        Engine?.Transport.SetTempoMap(_tempoMap); // keeps the musical position
        LoadSynthDrums();
        LoadKitTrack();
        LoadBand();
        UpdateBacking();
    }

    private MetronomeProgram Program(MetronomeSettings settings, MetronomeSounds sounds) =>
        new(MetronomeTrack.Build(MetronomeTrack.Bars(Timeline!, Song!), settings), sounds, _countInOver ? null : _countIn);

    private TimeSignature SignatureAt(long tick) =>
        Timeline!.Measures.LastOrDefault(m => m.StartTick <= tick) is { } bar ? Song!.Measures[bar.WrittenIndex].TimeSignature
            : Song!.Measures.Count > 0 ? Song.Measures[0].TimeSignature : TimeSignature.FourFour;

    public void Dispose()
    {
        _disposed = true;
        _drums?.Dispose();
        _band?.Dispose();
    }

    private AudioEngine Attach(AudioEngine engine)
    {
        if (_metronomeChannel is null || !engine.Mixer.Channels.Contains(_metronomeChannel))
            _metronomeChannel = engine.Mixer.Add("Metronome", _metronome, ignoresSolo: true); // always heard, also when another channel is soloed (#108)
        _metronomeChannel.Volume = (float)(Mix?.Metronome.Volume ?? _store.Load().Metronome.Volume);
        _metronomeChannel.Muted = MetronomeMuted;
        _metronomeChannel.Solo = MetronomeSolo;
        AttachDrums(engine);
        if (_backing is not null && (_backingChannel is null || !engine.Mixer.Channels.Contains(_backingChannel)))
        {
            _backingChannel = engine.Mixer.Add("Backing", _backing); // a new engine (driver change) gets them again
            _backingDrumsChannel = engine.Mixer.Add("Rec. drums", _backing.DrumsPart);
        }
        UpdateBacking();
        AttachKit(engine);
        PlaceVstChannels(engine);
        return engine;
    }

    // #206: the synth renders the song's drums only while they are heard from it. With a sample kit or a plug-in the kit track plays
    // them, and the synth stays idle (it rendered the whole song in the background before, allocating all the while). Loaded only on a
    // change: every load restarts its renderer.
    private bool _synthPlays;

    /// <summary>The song the synth renders now (#206, tests): null while a sample kit or plug-in plays the drums.</summary>
    internal Song? SynthSong => _synthLoaded?.Song;
    private (Song? Song, TempoMap? Map, DrumPlayback Synth)? _synthLoaded;

    private void LoadSynthDrums()
    {
        if (_drums is not { } synth)
            return;
        var song = _synthPlays && Timeline is not null && _tempoMap is not null ? Song : null;
        (Song?, TempoMap?, DrumPlayback) wanted = (song, song is null ? null : _tempoMap, synth);
        if (_synthLoaded == wanted)
            return;
        _synthLoaded = wanted;
        if (song is null)
            synth.LoadMidi(null, 0, null);
        else
            synth.Load(song, Timeline, _tempoMap!, DrumKitLayout.Weinberg);
    }

    // The drum synth renders at the engine's rate with the chosen SoundFont; either changing makes a new one.
    private void AttachDrums(AudioEngine engine)
    {
        var settings = _store.Load().DrumPlayback;
        var soundFont = SoundFontPath(settings);
        if (_drums is null || _drums.SampleRate != engine.SampleRate || _drumsSoundFont != soundFont)
        {
            var previous = _drums;
            _drums = new DrumPlayback(engine.SampleRate, ReadSoundFont(soundFont));
            _drumsSoundFont = soundFont;
            if (_drumsChannel is not null)
                engine.Mixer.Remove(_drumsChannel);
            _drumsChannel = null;
            previous?.Dispose();
        }
        // #86: with a sample kit the song's drums play from it.
        IMixerSource drums = SampleKit(settings) is null ? _drums : _kitTrack;
        _synthPlays = drums == _drums;
        LoadSynthDrums();
        if (_drumsChannel is { } current && (current.Source != drums || !engine.Mixer.Channels.Contains(current)))
        {
            engine.Mixer.Remove(current);
            _drumsChannel = null;
        }
        if (_drumsChannel is null)
        {
            _drumsChannel = engine.Mixer.Add("Drums", drums);
            if (drums == _kitTrack)
                LoadKitTrack();
        }
        PlaceVstChannels(engine); // after the Drums channel, which feeds them
        // The band (#62): a second synth with the same SoundFont.
        if (_band is null || _band.SampleRate != engine.SampleRate || _bandSoundFont != soundFont)
        {
            var previousBand = _band;
            _band = new DrumPlayback(engine.SampleRate, ReadSoundFont(soundFont));
            _bandSoundFont = soundFont;
            if (_bandChannel is not null)
                engine.Mixer.Remove(_bandChannel);
            _bandChannel = null;
            previousBand?.Dispose();
            LoadBand();
        }
        if (_bandChannel is null || !engine.Mixer.Channels.Contains(_bandChannel))
            _bandChannel = engine.Mixer.Add("Band", _band);
        DrumPlaybackSettingsChanged(settings);
    }

    /// <summary>The bundled Sonivox SoundFont (Apache-2.0), unless an own file is chosen and exists.</summary>
    public static string DefaultSoundFont { get; } = Path.Combine(AppContext.BaseDirectory, "SoundFonts", "sonivox.sf2");

    private static string SoundFontPath(DrumPlaybackSettings settings) =>
        settings.SoundFontPath is { } own && File.Exists(own) ? own : DefaultSoundFont;

    private byte[] ReadSoundFont(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
            return File.Exists(DefaultSoundFont) ? File.ReadAllBytes(DefaultSoundFont) : [];
        }
    }

    private async Task<MetronomeSounds> SoundsAsync(MetronomeSettings settings, int sampleRate)
    {
        if (_sounds is { } cached && SameSounds(cached.Settings, settings) && cached.Sounds.SampleRate == sampleRate)
            return cached.Sounds;
        Busy(1);
        try
        {
            // Speech synthesis and WAV decoding take a moment: off the UI thread.
            var sounds = await Task.Run(() => OperatingSystem.IsWindows()
                ? MetronomeSounds.Create(settings, sampleRate)
                : MetronomeSounds.BuiltIn(settings, sampleRate));
            _sounds = (settings, sounds);
            return sounds;
        }
        finally
        {
            Busy(-1);
        }
    }

    // Only these settings change the samples; the rest (on/off, subdivision, count-in, volume) only the clicks.
    private static bool SameSounds(MetronomeSettings a, MetronomeSettings b) =>
        a.Sound == b.Sound && a.AccentSound == b.AccentSound && a.SpokenCountIn == b.SpokenCountIn
        && a.CustomSoundPath == b.CustomSoundPath && a.CustomAccentPath == b.CustomAccentPath;
}

/// <summary>Which part of a backing recording plays (#158): the song mix's drum level (#157), all of it, without or only its drums.</summary>
public enum BackingPart
{
    Mix,
    Full,
    NoDrums,
    DrumsOnly,
    /// <summary>The recording and its drumless version half and half (#169): a misaligned drumless file sounds doubled.</summary>
    Both,
}
