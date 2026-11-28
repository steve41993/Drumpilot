using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Notation;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.Services;

/// <summary>
/// The drum sounds (#75, #86, #110, #200): the song's drums and the player's hits heard through Drumpilot, each from its own choice
/// (the built-in kit, the SoundFont's sounds, a sample kit or a VST3 instrument). A VST3 instrument plays on a channel of its own after
/// the strips that feed it ("Drums" and "Kit" only queue notes), so that channel's volume is the strip's: the song's instance follows
/// the Drums volume, the kit's own instance the Kit volume. One instance can serve both (the same plug-in, not switched to two): then
/// the Drums and Kit volumes are one, the Kit volume.
/// </summary>
public sealed partial class AudioService
{
    // #75: the kit heard through Drumpilot.
    private readonly KitSampler _kit = new();
    private MixerChannel? _kitChannel;
    private volatile bool _kitEnabled;

    /// <summary>Open-hi-hat sounds that closing the hi-hat cuts (the notation's open and half-open hi-hat).</summary>
    private static readonly int OpenHiHatKey = KitKey(new Drumpilot.Midi.MappedPad(DrumInstrument.HiHat, Articulation: Articulation.Open));

    private bool _kitMuted;

    /// <summary>The mixer's mute of the kit strip, for this session (#75).</summary>
    public bool KitMuted
    {
        get => _kitMuted;
        set
        {
            _kitMuted = value;
            UpdateKitChannel(_store.Load().DrumPlayback);
        }
    }

    /// <summary>The kit's sounds are rendered (#75), or its VST3 instrument is loaded (#110).</summary>
    public bool KitReady => _kit.Sounds is not null || _hitsSlot?.Instrument is not null;

    /// <summary>The kit plays through Drumpilot (#75): starts the engine (its sounds are rendered once it runs). Does nothing when
    /// switched off.</summary>
    public Task StartKitAsync() => _kitStart = _store.Load().DrumPlayback.KitEnabled ? EnsureEngineAsync() : Task.CompletedTask;

    private Task _kitStart = Task.CompletedTask;

    /// <summary>
    /// A hit, a cymbal grab or the hi-hat pedal from the kit, on the MIDI thread (#75): heard through Drumpilot when that is on, at the
    /// moment it was played (the audio clock) plus one buffer. Closing the hi-hat cuts an open hi-hat; a grab cuts its cymbal.
    /// The module's own velocity plays (#110 feedback): the mapping profile only says which drum the note is.
    /// </summary>
    public void PlayKit(Drumpilot.Midi.KitEvent e)
    {
        if (!_kitEnabled || Engine is not { } engine || _hitsSlot is not null) // a plug-in gets the module's own MIDI instead
            return;
        var frame = (long)engine.Clock.FrameAt(e.Timestamp);
        switch (e.Kind)
        {
            case Drumpilot.Midi.KitEventKind.Hit when e.Played is { } pad:
                if (pad.Instrument == DrumInstrument.HiHatPedal || pad.Instrument == DrumInstrument.HiHat && !pad.Articulation.HasFlag(Articulation.Open))
                    _kit.Stop(frame, OpenHiHatKey);
                _kit.Hit(frame, KitKey(pad), e.Raw); // the module's own velocity: the profile only says which drum it is
                break;
            case Drumpilot.Midi.KitEventKind.Choke when e.Pad is { } grabbed:
                _kit.Stop(frame, KitKey(grabbed));
                break;
            case Drumpilot.Midi.KitEventKind.Pedal when !e.HiHatOpen:
                _kit.Stop(frame, OpenHiHatKey);
                break;
        }
    }

    /// <summary>
    /// A MIDI message from the kit, on the MIDI thread (#110): with a VST3 instrument as the kit's sounds, the kit heard through Drumpilot
    /// is what the module sent (notes with their raw velocity, note-offs, the hi-hat pedal, cymbal grabs), so the plug-in plays it as it
    /// does standalone with the module's map, at the moment it was played plus one buffer.
    /// </summary>
    public void PlayKitMidi(Drumpilot.Midi.MidiMessage message)
    {
        if (!_kitEnabled || Engine is not { } engine || _hitsSlot?.Instrument is null)
            return;
        if (message.Kind is Drumpilot.Midi.MidiMessageKind.NoteOn or Drumpilot.Midi.MidiMessageKind.NoteOff
            or Drumpilot.Midi.MidiMessageKind.PolyAftertouch or Drumpilot.Midi.MidiMessageKind.ControlChange)
            _kit.Midi((long)engine.Clock.FrameAt(message.Timestamp), message.Status, message.Data1, message.Data2);
    }

    private Drumpilot.Midi.MappingProfile _kitProfile = Drumpilot.Midi.MappingProfile.GeneralMidi;

    /// <summary>The kit's mapping profile (#110): a VST3 instrument plays the song's drums on the module's own notes, as the player's hits.</summary>
    public Drumpilot.Midi.MappingProfile KitProfile
    {
        get => _kitProfile;
        set
        {
            if (value == _kitProfile)
                return;
            _kitProfile = value;
            if (_songVst.Instrument is not null)
                LoadKitTrack();
        }
    }

    // The module's note for a notated drum (#110): the profile's note for its instrument and zone (the open note of an open hi-hat, if
    // the module has one); null if the profile has none.
    internal static int? ModuleNote(Note note, Drumpilot.Midi.MappingProfile profile)
    {
        var pads = profile.Pads.Where(p => p.Pad.Instrument == note.Instrument && p.Notes.Count > 0).ToList();
        var pad = pads.FirstOrDefault(p => p.Pad.Zone == note.Zone) ?? pads.FirstOrDefault(p => p.Pad.Zone == Zone.Default) ?? pads.FirstOrDefault();
        if (pad is null)
            return null;
        if (note.Articulation.HasFlag(Articulation.Open) && pad.OpenNotes is { Count: > 0 } open)
            return open[0];
        return pad.Notes.FirstOrDefault(n => !pad.IsOpenNote(n), pad.Notes[0]);
    }

    // The hi-hat pedal's position for a notated hi-hat (#110), on the profile's controller: open 0, half open in the middle of the open
    // range, closed 127; −1 for other drums.
    internal static int PedalValue(Note note, Drumpilot.Midi.MappingProfile profile) => note.Instrument switch
    {
        DrumInstrument.HiHat when note.Articulation.HasFlag(Articulation.Open) => 0,
        DrumInstrument.HiHat when note.Articulation.HasFlag(Articulation.HalfOpen) => profile.HalfOpenValue, // #77: inside the calibrated band
        DrumInstrument.HiHat or DrumInstrument.HiHatPedal => 127,
        _ => -1,
    };

    /// <summary>The General MIDI key a pad sounds with, as in the drum playback.</summary>
    private static int KitKey(Drumpilot.Midi.MappedPad pad)
    {
        var kit = DrumKitLayout.Weinberg;
        return kit.Glyphs[kit.ArticulationIndex(new Note(0, pad.Instrument, pad.Zone, Dynamic.Normal, pad.Articulation))].MidiNote;
    }

    private void UpdateKitChannel(DrumPlaybackSettings settings)
    {
        _kitEnabled = settings.KitEnabled;
        if (_kitChannel is { } channel)
        {
            channel.Volume = settings.KitVolume;
            channel.Muted = !settings.KitEnabled || _kitMuted;
        }
        UpdateVstGains(settings);
    }

    // #86: the song's drums with a sample kit.
    private readonly KitTrack _kitTrack = new();

    // Kits and plug-ins that could not be loaded: the SoundFont's sounds play instead until the choice changes.
    private readonly ConcurrentDictionary<string, byte> _failedKits = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Why the chosen sample kit or plug-in could not be loaded (#86; the SoundFont plays instead), or null.</summary>
    [ObservableProperty]
    private string? _kitError;

    /// <summary>The built-in sample kit (#86): made from Naked Drums by Wilkinson Audio, CC BY 4.0.</summary>
    public static string BuiltInKit { get; } = Path.Combine(AppContext.BaseDirectory, "Kits", "NakedDrums", "Naked Drums.sfz");

    // A choice as it plays, when it is there and loaded: the chosen kit or plug-in, or the built-in kit (Windows, where samples are
    // decoded); null = the SoundFont's sounds.
    private string? Playable(string? choice)
    {
        var path = choice ?? (OperatingSystem.IsWindows() ? BuiltInKit : "");
        var there = File.Exists(path) || VstPlugin.IsPlugin(path) && Directory.Exists(path); // a VST3 bundle is a folder
        return path.Length > 0 && there && !_failedKits.ContainsKey(path) ? path : null;
    }

    /// <summary>What the song's drums play with (#86): a sample kit or plug-in; null = the SoundFont's synth.</summary>
    private string? SampleKit(DrumPlaybackSettings settings) => Playable(settings.KitPath);

    /// <summary>A sound choice changed (#86, #200): the running output picks it up.</summary>
    public void KitSourceChanged()
    {
        _failedKits.Clear();
        KitError = null;
        if (Engine is { } engine)
            Attach(engine);
    }

    // The engine runs: the kit's channel and the sounds of the song's drums and of the kit, each from its choice: a VST3 instrument (an
    // instance of its own, or the song's when both share it), or sounds of a sample kit or rendered from the SoundFont at the engine's
    // rate (loaded once per source and rate, and shared when both use the same).
    private void AttachKit(AudioEngine engine)
    {
        if (_kitChannel is null || !engine.Mixer.Channels.Contains(_kitChannel))
            _kitChannel = engine.Mixer.Add("Kit", _kit, ignoresSolo: true); // the player's own hits are always heard
        var settings = _store.Load().DrumPlayback;
        var rate = engine.SampleRate;
        var soundFont = SoundFontPath(settings);

        var song = SampleKit(settings);
        if (OperatingSystem.IsWindows() && VstPlugin.IsPlugin(song))
        {
            UseSongSounds(null, soundFont, rate);
            AttachVst(_songVst, engine, song!, settings.VstStates?.GetValueOrDefault(song!));
        }
        else
        {
            DropVst(_songVst);
            UseSongSounds(song, soundFont, rate);
        }

        var hits = settings.KitEnabled ? Playable(settings.KitChoice()) : null;
        if (!settings.KitEnabled)
        {
            _hitsSlot = null;
            DropVst(_kitVst);
            UseHitsSounds(null, null, rate);
        }
        else if (OperatingSystem.IsWindows() && VstPlugin.IsPlugin(hits))
        {
            UseHitsSounds(null, null, rate);
            if (settings.SharesPlugin() && song == hits)
            {
                _hitsSlot = _songVst;
                DropVst(_kitVst);
            }
            else
            {
                _hitsSlot = _kitVst;
                var key = song == hits ? DrumPlaybackSettings.KitStateKey(hits!) : hits!;
                var states = settings.VstStates;
                AttachVst(_kitVst, engine, hits!, states?.GetValueOrDefault(key) ?? states?.GetValueOrDefault(hits!), key);
            }
        }
        else
        {
            _hitsSlot = null;
            DropVst(_kitVst);
            UseHitsSounds(hits ?? "", soundFont, rate); // "" = the SoundFont's sounds
        }
        PruneSounds();
        UseInstruments();
        UpdateKitChannel(settings);
    }

    // Sounds of a sample kit (or rendered from the SoundFont) per source and rate; the song's drums and the kit share one load.
    private readonly Dictionary<(string Source, int Rate), Task<(KitSounds Sounds, string? Error)>> _soundLoads = [];
    private (string Source, int Rate)? _songSounds;
    private (string Source, int Rate)? _hitsSounds;

    private Task<(KitSounds Sounds, string? Error)> SoundsFor(string kitPath, string soundFont, int rate)
    {
        var key = (kitPath.Length > 0 ? kitPath : soundFont, rate);
        if (_soundLoads.TryGetValue(key, out var load))
            return load;
        var data = ReadSoundFont(soundFont);
        var keys = DrumKitLayout.Weinberg.Glyphs.Select(g => g.MidiNote).Distinct().ToList();
        return _soundLoads[key] = Task.Run(() =>
        {
            if (kitPath.Length == 0)
                return (KitSounds.FromSoundFont(data, rate, keys), (string?)null);
            try
            {
                return OperatingSystem.IsWindows() ? (WithSoundFont(SfzKit.Load(kitPath, rate, keys), data, keys), null)
                    : throw new InvalidDataException("Windows only");
            }
            catch (InvalidDataException e)
            {
                _failedKits[kitPath] = 0;
                return (KitSounds.FromSoundFont(data, rate, keys), e.Message);
            }
        });
    }

    // The song's drums from a sample kit (null: the SoundFont's synth or a plug-in plays them).
    private async void UseSongSounds(string? kitPath, string soundFont, int rate)
    {
        if (kitPath is null)
        {
            _songSounds = null;
            _kitTrack.Sounds = null;
            return;
        }
        var key = (kitPath, rate);
        if (_songSounds == key)
            return;
        _songSounds = key;
        _kitTrack.Sounds = null;
        var (sounds, error) = await SoundsFor(kitPath, soundFont, rate);
        if (_songSounds != key)
            return;
        if (error is null)
        {
            _kitTrack.Sounds = sounds;
            return;
        }
        KitError = error;
        _songSounds = null;
        if (Engine is { } running)
            AttachDrums(running); // the SoundFont's synth plays the song's drums again
    }

    // The kit's hits from a sample kit, "" = the SoundFont's sounds (null: switched off, or a plug-in plays them).
    private async void UseHitsSounds(string? kitPath, string? soundFont, int rate)
    {
        if (kitPath is null || soundFont is null)
        {
            _hitsSounds = null;
            _kit.Sounds = null;
            return;
        }
        var key = (kitPath.Length > 0 ? kitPath : soundFont, rate);
        if (_hitsSounds == key)
            return;
        _hitsSounds = key;
        var (sounds, error) = await SoundsFor(kitPath, soundFont, rate);
        if (_hitsSounds != key)
            return;
        _kit.Sounds = sounds; // a kit that cannot be read: the SoundFont's sounds
        if (error is not null)
            KitError = error;
    }

    // Loads nobody uses any more are let go (their memory).
    private void PruneSounds()
    {
        foreach (var key in _soundLoads.Keys.Where(k => k != _songSounds && k != _hitsSounds).ToList())
            _soundLoads.Remove(key);
    }

    // #110, #200: VST3 instruments. A big drum plug-in holds its kit in memory (≈ 1 GB): the song's instance, and the kit's own one only
    // when the kit uses another plug-in or the player chose two instances of the same.
    private sealed class VstSlot(string channelName)
    {
        public string ChannelName { get; } = channelName;
        public (string Path, int Rate)? For { get; set; }
        public string StateKey { get; set; } = "";
        public VstPlugin? Plugin { get; set; }
        public VstInstrument? Instrument { get; set; }
        public MixerChannel? Channel { get; set; }
        public bool LoadingNow { get; set; }
        public Task Load { get; set; } = Task.CompletedTask;
    }

    private readonly VstSlot _songVst = new("Drum plug-in");
    private readonly VstSlot _kitVst = new("Kit plug-in");
    private VstSlot? _hitsSlot; // the instance the kit's hits go to: the kit's own, the song's (shared), or none

    /// <summary>The loaded VST3 instrument of the song's drums, else the kit's (tests).</summary>
    internal VstPlugin? LoadedVst => _songVst.Plugin ?? _kitVst.Plugin;

    /// <summary>The kit's own instance (#200, tests); null when it shares the song's or plays samples.</summary>
    internal VstPlugin? KitVst => _kitVst.Plugin;

    /// <summary>The song's drums' VST3 instrument's name (#110), or null.</summary>
    [ObservableProperty]
    private string? _vstName;

    /// <summary>The kit's own VST3 instance's name (#200), or null (none, or it shares the song's).</summary>
    [ObservableProperty]
    private string? _kitVstName;

    /// <summary>A VST3 instrument is loading (#110).</summary>
    [ObservableProperty]
    private bool _vstLoading;

    /// <summary>The VST3 instruments' loads: completes when they are loaded or failed (#197, the splash waits for it).</summary>
    public Task VstLoad => Task.WhenAll(_songVst.Load, _kitVst.Load);

    /// <summary>
    /// The VST3 instrument a start loads (#197): when the kit is heard through Drumpilot the engine starts at once, with the kit's and
    /// the song's sounds; the first of them that is a plug-in and there; else null.
    /// </summary>
    public static string? StartPlugin(DrumPlaybackSettings settings) =>
        !OperatingSystem.IsWindows() || !settings.KitEnabled ? null
            : new[] { settings.KitChoice(), settings.KitPath }.FirstOrDefault(p => VstPlugin.IsPlugin(p) && (Directory.Exists(p) || File.Exists(p)));

    /// <summary>
    /// The kit is ready to be heard (#197): the engine started for it and its VST3 instruments loaded (or failed); completes at once
    /// when it is switched off.
    /// </summary>
    public async Task WhenKitStartedAsync()
    {
        await _kitStart;
        await VstLoad;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void AttachVst(VstSlot slot, AudioEngine engine, string path, string? savedState, string? stateKey = null)
    {
        var rate = engine.SampleRate;
        if (slot.For != (path, rate))
        {
            DropVst(slot);
            slot.For = (path, rate);
        }
        slot.StateKey = stateKey ?? path;
        if (slot.Plugin is null && !slot.LoadingNow)
        {
            slot.LoadingNow = true;
            VstLoading = true;
            slot.Load = LoadVstAsync(slot, path, rate, savedState is null ? null : Convert.FromBase64String(savedState));
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task LoadVstAsync(VstSlot slot, string path, int rate, byte[]? state)
    {
        VstPlugin? plugin = null;
        string? error = null;
        try
        {
            plugin = await VstPlugin.LoadAsync(path, rate, state);
        }
        catch (InvalidDataException e)
        {
            error = e.Message;
        }
        slot.LoadingNow = false;
        VstLoading = _songVst.LoadingNow || _kitVst.LoadingNow;
        if (slot.For != (path, rate))
        {
            plugin?.Dispose(); // another source was chosen meanwhile
            return;
        }
        if (plugin is null)
        {
            // The built-in kit's or the SoundFont's sounds take over, as for a sample kit that cannot be read.
            KitError = error;
            _failedKits[path] = 0;
            DropVst(slot);
            if (Engine is { } running)
                Attach(running);
            return;
        }
        plugin.EditorClosed += p => SaveVstState(p, slot.StateKey);
        slot.Plugin = plugin;
        slot.Instrument = new VstInstrument(plugin);
        UseInstruments();
    }

    // The instruments to the strips that feed them, the names, the song's notes (the module's with a plug-in) and the channels.
    private void UseInstruments()
    {
        if (OperatingSystem.IsWindows())
        {
            _kitTrack.Instrument = _songVst.Instrument;
            _kit.Instrument = _hitsSlot?.Instrument;
        }
        VstName = _songVst.Plugin?.Name;
        KitVstName = _hitsSlot == _kitVst ? _kitVst.Plugin?.Name : null;
        LoadKitTrack();
        if (Engine is { } engine)
            PlaceVstChannels(engine);
    }

    // The instruments' channels come last, the song's first: each renders the notes the strips before it queued for the same block.
    private void PlaceVstChannels(AudioEngine engine)
    {
        VstSlot[] slots = [_songVst, _kitVst];
        foreach (var slot in slots)
            if (slot.Instrument is null && slot.Channel is { } stale)
            {
                engine.Mixer.Remove(stale);
                slot.Channel = null;
            }
        var active = slots.Where(s => s.Instrument is not null).ToList();
        var channels = engine.Mixer.Channels;
        var placed = channels.Count >= active.Count
            && active.Select((s, i) => s.Channel is not null && channels[channels.Count - active.Count + i] == s.Channel).All(ok => ok);
        if (!placed)
            foreach (var slot in active)
            {
                if (slot.Channel is { } old)
                    engine.Mixer.Remove(old);
                slot.Channel = engine.Mixer.Add(slot.ChannelName, slot.Instrument!, ignoresSolo: true); // the strips feeding it decide what is heard
            }
        UpdateVstGains(_store.Load().DrumPlayback);
    }

    // #200: an instrument's channel is as loud as the strip it plays: the song's instance the Drums volume, the kit's own the Kit volume,
    // one instance for both the Kit volume (the Drums volume is linked to it then).
    private void UpdateVstGains(DrumPlaybackSettings settings)
    {
        if (_songVst.Channel is { } song)
            song.Volume = _hitsSlot == _songVst ? settings.KitVolume : (float)(Mix?.Drums.Volume ?? settings.Volume);
        if (_kitVst.Channel is { } kit)
            kit.Volume = settings.KitVolume;
    }

    // #206: what a play costs: the engine's and the mixer's render times from its start, and the process's GC and settings reads since.
    private (int Gen0, int Gen1, int Gen2, TimeSpan Pause, long Allocated, long SettingsLoads, long Started)? _measureFrom;

    private void StartMeasuring(AudioEngine engine)
    {
        engine.Stats.Reset();
        foreach (var channel in engine.Mixer.Channels)
            channel.ResetStats();
        _measureFrom = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(), GC.GetTotalAllocatedBytes(),
            SettingsStore.Loads, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// The process's numbers since the last play started (#206, dev tools): GC collections per generation, GC pause time, allocated
    /// megabytes and settings reads, and the seconds they cover; null before the first play.
    /// </summary>
    internal object? Measured() => _measureFrom is not { } from ? null : new
    {
        Seconds = Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(from.Started).TotalSeconds, 1),
        Gen0 = GC.CollectionCount(0) - from.Gen0,
        Gen1 = GC.CollectionCount(1) - from.Gen1,
        Gen2 = GC.CollectionCount(2) - from.Gen2,
        GcPauseMs = Math.Round((GC.GetTotalPauseDuration() - from.Pause).TotalMilliseconds, 1),
        AllocatedMb = Math.Round((GC.GetTotalAllocatedBytes() - from.Allocated) / 1048576.0, 1),
        SettingsLoads = SettingsStore.Loads - from.SettingsLoads,
    };

    /// <summary>The Drums and Kit volumes are one (#200): one VST3 instance plays the song's drums and the heard kit.</summary>
    public bool VolumesLinked => _store.Load().DrumPlayback.SharesPlugin();

    // The user closed a plug-in's window: its state (the kit chosen in it …) is saved for the next start.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async void SaveVstState(VstPlugin plugin, string key)
    {
        var state = await plugin.GetStateAsync();
        if (state.Length == 0)
            return;
        var all = _store.Load();
        var states = new Dictionary<string, string>(all.DrumPlayback.VstStates ?? []) { [key] = Convert.ToBase64String(state) };
        _store.Save(all with { DrumPlayback = all.DrumPlayback with { VstStates = states } });
    }

    /// <summary>Shows a VST3 instrument's window (#110): the song's drums', or with <paramref name="kit"/> the kit's (#200); false when
    /// none is loaded or it has none.</summary>
    public async Task<bool> ShowVstEditorAsync(bool kit = false)
    {
        if (!OperatingSystem.IsWindows() || (kit ? _hitsSlot : _songVst)?.Plugin is not { } plugin)
            return false;
        var role = kit && _hitsSlot == _kitVst && _songVst.Plugin is not null ? $" ({Resources.Strings.MixerKit})" : "";
        return await plugin.ShowEditorAsync($"{plugin.Name}{role} – Drumpilot");
    }

    // No VST3 instrument in this slot any more: off the mixer first, unloaded a moment later (the audio thread may be in a block).
    private void DropVst(VstSlot slot)
    {
        if (!OperatingSystem.IsWindows() || slot.For is null && slot.Plugin is null)
            return;
        var plugin = slot.Plugin;
        slot.Plugin = null;
        slot.Instrument = null;
        slot.For = null;
        UseInstruments();
        if (plugin is not null)
            _ = Task.Delay(500).ContinueWith(_ => plugin.Dispose(), TaskScheduler.Default);
    }

    // A sample kit with the keys it has no sound for (a cowbell, a clap …) from the SoundFont: its loudest strike, which the kit's
    // velocity curve then scales.
    internal static KitSounds WithSoundFont(KitSounds kit, byte[] soundFont, IReadOnlyCollection<int> keys)
    {
        var missing = keys.Where(k => !kit.Keys.ContainsKey(k)).ToList();
        if (missing.Count == 0 || soundFont.Length == 0)
            return kit;
        var rendered = KitSounds.FromSoundFont(soundFont, kit.SampleRate, missing, velocities: [127]);
        var all = kit.Keys.ToDictionary();
        foreach (var (key, layers) in rendered.Keys)
            all[key] = layers;
        return new KitSounds(kit.SampleRate, all, kit.Curve);
    }

    // The song's hits for the sample kit, at the transport's song frames; a closed hi-hat or the pedal cuts an open one.
    private void LoadKitTrack()
    {
        if (Engine is not { } engine || Timeline is null || _tempoMap is null)
        {
            _kitTrack.Load(null);
            return;
        }
        var closed = new[] { KitKey(new Drumpilot.Midi.MappedPad(DrumInstrument.HiHat)), KitKey(new Drumpilot.Midi.MappedPad(DrumInstrument.HiHatPedal)) };
        var map = _tempoMap;
        long Frame(long tick) => (long)Math.Round(map.ToSeconds(tick) * engine.SampleRate);
        if (_songVst.Instrument is not null)
        {
            // #110: the module's own notes, and the pedal's position before each hi-hat, as the player's hits reach the plug-in.
            var profile = _kitProfile;
            _kitTrack.Load(DrumMidi.NoteHits(Timeline, map, DrumKitLayout.Weinberg).Select(h =>
                PedalValue(h.Note, profile) is var pedal and >= 0
                    ? new KitHit(Frame(h.Tick), ModuleNote(h.Note, profile) ?? h.Key, h.Velocity, Controller: profile.HiHatController, ControllerValue: pedal)
                    : new KitHit(Frame(h.Tick), ModuleNote(h.Note, profile) ?? h.Key, h.Velocity)));
            return;
        }
        _kitTrack.Load(DrumMidi.Hits(Timeline, map, DrumKitLayout.Weinberg).Select(h =>
            new KitHit(Frame(h.Tick), h.Key, h.Velocity, closed.Contains(h.Key) ? OpenHiHatKey : -1)));
    }
}
