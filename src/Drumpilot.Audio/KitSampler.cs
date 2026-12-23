using AlphaTab.Core.EcmaScript;
using AlphaTab.Midi;
using AlphaTab.Synth;

namespace Drumpilot.Audio;

/// <summary>One recorded strike of a drum sound: stereo, interleaved, at the kit's sample rate. Layers of a key with the same
/// <paramref name="Velocity"/> are round-robin variants of one strength.</summary>
/// <param name="Velocity">The loudest velocity this layer plays (the top of its range).</param>
/// <param name="Gain">The layer's own level (an SFZ region's volume).</param>
public sealed record KitLayer(int Velocity, float[] Stereo, float Gain = 1);

/// <summary>How a hit's velocity sets the level of the layer it plays.</summary>
public enum VelocityCurve
{
    /// <summary>The layer was recorded at its velocity; softer hits scale it down in proportion (rendered SoundFont strikes).</summary>
    RelativeToLayer,

    /// <summary>The SFZ default: amplitude follows (velocity / 127)², whatever the layer (amp_veltrack 100 %).</summary>
    Squared,
}

/// <summary>
/// The sounds a kit plays (#75, #86): per General MIDI key a few strikes at rising velocities, some with round-robin variants. Rendered
/// once from the drum playback's SoundFont (<see cref="FromSoundFont"/>) or loaded from a sample kit (<see cref="SfzKit"/>).
/// </summary>
public sealed class KitSounds(int sampleRate, IReadOnlyDictionary<int, KitLayer[]> keys, VelocityCurve curve = VelocityCurve.RelativeToLayer)
{
    /// <summary>The velocities a SoundFont key is rendered at.</summary>
    public static readonly int[] Velocities = [40, 80, 127];

    private const double SlotSeconds = 4; // a cymbal rings out within this; drums are trimmed far shorter
    private const float Silence = 1e-4f; // about −80 dB: the tail below this is cut
    private const int Guard = 1; // tenths of a second left out before the next strike (the synth starts a note a little early)

    public int SampleRate { get; } = sampleRate;

    /// <summary>Per key its layers, softest first.</summary>
    public IReadOnlyDictionary<int, KitLayer[]> Keys { get; } = keys;

    public VelocityCurve Curve { get; } = curve;

    /// <summary>The layer for a velocity (the softest strength at least as loud, the loudest otherwise; among its variants the
    /// <paramref name="round"/>-th) and its gain.</summary>
    public (KitLayer Layer, float Gain)? Find(int key, int velocity, int round = 0)
    {
        if (!Keys.TryGetValue(key, out var layers) || layers.Length == 0)
            return null;
        // Plain loops: this runs on the audio thread for every hit, where garbage costs pauses (#233).
        var top = layers[^1].Velocity;
        foreach (var candidate in layers)
            if (candidate.Velocity >= velocity)
            {
                top = candidate.Velocity;
                break;
            }
        var variants = 0;
        foreach (var candidate in layers)
            variants += candidate.Velocity == top ? 1 : 0;
        var variant = (round % variants + variants) % variants;
        var layer = layers[^1];
        foreach (var candidate in layers)
            if (candidate.Velocity == top && variant-- == 0)
            {
                layer = candidate;
                break;
            }
        var level = Curve == VelocityCurve.Squared
            ? MathF.Pow(Math.Clamp(velocity, 1, 127) / 127f, 2)
            : Math.Clamp(velocity / (float)layer.Velocity, 0f, 1f);
        return (layer, level * layer.Gain);
    }

    /// <summary>
    /// Renders every key at <paramref name="velocities"/> (default <see cref="Velocities"/>) with the SoundFont: one MIDI file, a
    /// strike every few seconds on the percussion channel, cut into one-shots whose silent tails are trimmed. Takes a few seconds; run
    /// it off the UI thread.
    /// </summary>
    public static KitSounds FromSoundFont(byte[] soundFont, int sampleRate, IEnumerable<int> keys, IReadOnlyList<int>? velocities = null,
        CancellationToken cancel = default)
    {
        var strikes = keys.Distinct().Order().SelectMany(k => (velocities ?? Velocities).Select(v => (Key: k, Velocity: v))).ToList();
        var midi = new MidiFile { Division = 960 };
        var handler = new AlphaSynthMidiFileHandler(midi, true);
        handler.AddTempo(0, 60); // a quarter is a second
        handler.AddProgramChange(0, 0, DrumMidi.Channel, 0);
        handler.AddControlChange(0, 0, DrumMidi.Channel, ControllerType.VolumeCoarse, 127);
        for (var i = 0; i < strikes.Count; i++)
            handler.AddNote(0, (long)(i * SlotSeconds * 960), 240, strikes[i].Key, strikes[i].Velocity, DrumMidi.Channel);
        handler.FinishTrack(0, (long)(strikes.Count * SlotSeconds * 960));

        var exporter = new AlphaSynthAudioExporter(new AudioExportOptions { SampleRate = sampleRate });
        exporter.LoadMidiFile(midi);
        exporter.Setup();
        exporter.LoadSoundFont(new Uint8Array(soundFont));
        var slot = (int)(SlotSeconds * sampleRate) * 2;
        var all = new float[strikes.Count * slot];
        var written = 0;
        while (written < all.Length)
        {
            cancel.ThrowIfCancellationRequested();
            var chunk = exporter.Render(500);
            if (chunk is null || chunk.Samples.Length == 0)
                break;
            var count = Math.Min((int)chunk.Samples.Length, all.Length - written);
            for (var i = 0; i < count; i++)
                all[written + i] = (float)chunk.Samples[i];
            written += count;
        }

        var result = new Dictionary<int, KitLayer[]>();
        foreach (var group in strikes.Select((s, i) => (s, i)).GroupBy(x => x.s.Key))
            result[group.Key] = group.Select(x => new KitLayer(x.s.Velocity, Trim(all.AsSpan(x.i * slot, slot - Guard * sampleRate / 10 * 2)))).ToArray();
        return new KitSounds(sampleRate, result);
    }

    /// <summary>The strike up to where it stays below the silence threshold, with a short fade so the cut does not click (one still
    /// ringing at the end fades over its last 5 %).</summary>
    internal static float[] Trim(ReadOnlySpan<float> slot)
    {
        var end = slot.Length;
        while (end > 0 && Math.Abs(slot[end - 1]) < Silence)
            end--;
        end += end % 2;
        end = Math.Min(end, slot.Length - slot.Length % 2);
        var sound = slot[..end].ToArray();
        var fade = Math.Min(sound.Length / 2, end == slot.Length ? slot.Length / 20 : 256) & ~1;
        for (var i = 0; i < fade; i += 2)
        {
            var g = i / (float)fade;
            sound[^(i + 1)] *= g;
            sound[^(i + 2)] *= g;
        }
        return sound;
    }
}

/// <summary>
/// The voices of a kit on the audio thread (#75, #86): one-shots started at a stream frame, faded out on a stop, mixed without
/// allocating. Round-robin variants take turns per key. Used by <see cref="KitSampler"/> (the player's hits) and <see cref="KitTrack"/>
/// (the song's drums).
/// </summary>
internal sealed class VoicePool : IKitVoices
{
    private const int MaxVoices = 48;
    private const int FadeFrames = 480; // 10 ms at 48 kHz: how a stopped sound ends

    private readonly Voice[] _voices = new Voice[MaxVoices];
    private readonly int[] _rounds = new int[128];

    private struct Voice
    {
        public float[]? Sound;
        public int Key;
        public int Position;   // in samples (interleaved)
        public long Start;     // stream frame it begins on
        public float Gain;
        public long FadeFrom;  // stream frame a stop starts fading it; long.MaxValue = rings out
    }

    public int Active => _voices.Count(v => v.Sound is not null);

    /// <summary>A strike of <paramref name="key"/> at <paramref name="velocity"/> from stream frame <paramref name="at"/>; a free
    /// voice, or the one that has played longest.</summary>
    public void Start(KitSounds? sounds, int key, int velocity, long at)
    {
        if ((uint)key >= 128 || sounds?.Find(key, velocity, _rounds[key]++) is not var (layer, gain) || layer.Stereo.Length < 2)
            return; // no sound for the key, or a silent one (a SoundFont without this drum gives an empty strike, #233)
        var slot = 0;
        for (var v = 0; v < MaxVoices; v++)
        {
            if (_voices[v].Sound is null)
            {
                slot = v;
                break;
            }
            if (_voices[v].Start < _voices[slot].Start)
                slot = v;
        }
        _voices[slot] = new Voice { Sound = layer.Stereo, Key = key, Position = 0, Start = at, Gain = gain, FadeFrom = long.MaxValue };
    }

    /// <summary>What sounds of <paramref name="key"/> (and <paramref name="key2"/>), started before <paramref name="at"/>, fades out
    /// from there.</summary>
    public void Stop(int key, int key2, long at)
    {
        for (var v = 0; v < MaxVoices; v++)
            if (_voices[v].Sound is not null && (_voices[v].Key == key || _voices[v].Key == key2) && _voices[v].Start <= at)
                _voices[v].FadeFrom = Math.Min(_voices[v].FadeFrom, at);
    }

    // Raw MIDI is for a plug-in (#110); samples play strikes.
    public void Raw(int status, int data1, int data2, long at)
    {
    }

    /// <summary>Stops everything at once (a seek, a new song).</summary>
    public void Clear()
    {
        for (var v = 0; v < MaxVoices; v++)
            _voices[v].Sound = null;
    }

    public void Mix(Span<float> stereo, long blockStart, int frames)
    {
        var blockEnd = blockStart + frames;
        for (var v = 0; v < MaxVoices; v++)
        {
            ref var voice = ref _voices[v];
            if (voice.Sound is not { } sound)
                continue;
            for (var frame = Math.Max(blockStart, voice.Start); frame < blockEnd; frame++)
            {
                var gain = voice.Gain;
                if (frame >= voice.FadeFrom)
                {
                    var faded = frame - voice.FadeFrom;
                    if (faded >= FadeFrames)
                    {
                        voice.Sound = null;
                        break;
                    }
                    gain *= 1 - faded / (float)FadeFrames;
                }
                var i = (int)(frame - blockStart) * 2;
                stereo[i] += sound[voice.Position] * gain;
                stereo[i + 1] += sound[voice.Position + 1] * gain;
                voice.Position += 2;
                if (voice.Position >= sound.Length)
                {
                    voice.Sound = null;
                    break;
                }
            }
        }
    }
}

/// <summary>
/// Plays the kit's hits through Drumpilot (#75): a mixer source that starts one-shots at the stream frame each hit maps to, plus a
/// constant delay of one buffer (so the hits keep their timing instead of landing on buffer edges). Hits come from the MIDI thread
/// through a small lock-free queue. Closing the hi-hat or grabbing a cymbal fades out what still rings of it.
/// </summary>
public sealed class KitSampler : IMixerSource
{
    private const int QueueSize = 256;

    private readonly Event[] _queue = new Event[QueueSize];
    private readonly VoicePool _pool = new();
    private volatile IKitVoices _voices;
    private long _queueWrite; // MIDI thread
    private long _queueRead;  // audio thread
    private KitSounds? _sounds;
    private long _lastBlockFrames;
    private long _mixedUntil; // the stream frame after the last block mixed

    private enum EventKind : byte { Hit, Stop, Midi }

    // A: key or MIDI status; B: velocity or data 1; C: the second key or data 2.
    private readonly record struct Event(EventKind Kind, long Frame, int A, int B, int C);

    public KitSampler() => _voices = _pool;

    /// <summary>A VST3 instrument (#110) that plays the hits instead of <see cref="Sounds"/>; null = the sounds.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public VstInstrument? Instrument
    {
        get => _instrument;
        set => (_instrument, _voices) = (value, value?.Voices ?? (IKitVoices)_pool);
    }

    private VstInstrument? _instrument;

    /// <summary>The sounds; null = silent. Swapped whole (a new SoundFont, kit or sample rate makes new ones).</summary>
    public KitSounds? Sounds
    {
        get => Volatile.Read(ref _sounds);
        set => Volatile.Write(ref _sounds, value);
    }

    /// <summary>A hit heard at <paramref name="streamFrame"/> (from the audio clock), one buffer later.</summary>
    public void Hit(long streamFrame, int key, int velocity) => Enqueue(new Event(EventKind.Hit, streamFrame, key, velocity, -1));

    /// <summary>What still rings of <paramref name="key"/> (and <paramref name="key2"/>) fades out from <paramref name="streamFrame"/>:
    /// the hi-hat closing, a cymbal grabbed.</summary>
    public void Stop(long streamFrame, int key, int key2 = -1) => Enqueue(new Event(EventKind.Stop, streamFrame, key, 0, key2));

    /// <summary>A MIDI message as the drum module sent it, heard at <paramref name="streamFrame"/> one buffer later: what a VST3
    /// instrument (#110) plays, as it would standalone with the module's map. Samples ignore it.</summary>
    public void Midi(long streamFrame, int status, int data1, int data2) => Enqueue(new Event(EventKind.Midi, streamFrame, status, data1, data2));

    /// <summary>Voices sounding now (tests).</summary>
    public int ActiveVoices => _pool.Active;

    private void Enqueue(in Event e)
    {
        var write = Interlocked.Read(ref _queueWrite);
        if (write - Interlocked.Read(ref _queueRead) >= QueueSize)
            return; // a flood of hits: drop rather than block the MIDI thread
        _queue[write % QueueSize] = e;
        Interlocked.Exchange(ref _queueWrite, write + 1);
    }

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        var voices = _voices;
        var sounds = Sounds;
        // One buffer of delay: a hit that happened during the last buffer sounds at the same place in this one.
        var delay = Math.Max(_lastBlockFrames, block.Frames);
        _lastBlockFrames = block.Frames;
        // A muted channel is not mixed: its hits wait in the queue. Unmuted, those of long ago do not all sound at once (#233). Only
        // after such a gap: a hit's frame is an estimate from the audio clock, and one that lags must not cost a hit.
        var longAgo = block.StreamFrame - block.SampleRate / 4;
        var resumed = _mixedUntil < longAgo;
        _mixedUntil = block.StreamFrame + block.Frames;
        var write = Interlocked.Read(ref _queueWrite);
        while (_queueRead < write)
        {
            var e = _queue[_queueRead % QueueSize];
            var at = Math.Max(e.Frame + delay, block.StreamFrame);
            var stale = resumed && e.Frame + delay < longAgo; // what only stops or controls still counts
            switch (e.Kind)
            {
                case EventKind.Hit when stale:
                case EventKind.Midi when stale && (e.A & 0xF0) == 0x90 && e.C > 0:
                    break;
                case EventKind.Hit:
                    voices.Start(sounds, e.A, e.B, at);
                    break;
                case EventKind.Stop:
                    voices.Stop(e.A, e.C, at);
                    break;
                default:
                    voices.Raw(e.A, e.B, e.C, at);
                    break;
            }
            Interlocked.Exchange(ref _queueRead, _queueRead + 1);
        }
        voices.Mix(stereo, block.StreamFrame, block.Frames);
    }
}

/// <summary>A hit of the song for <see cref="KitTrack"/>: its song frame, key and velocity, and the key it stops (an open hi-hat that
/// closes; −1 = none). For a VST3 instrument (#110) a controller can go just before it: the hi-hat pedal's position.</summary>
public readonly record struct KitHit(long Frame, int Key, int Velocity, int Stops = -1, int Controller = -1, int ControllerValue = 0);

/// <summary>
/// The song's drums played with a sample kit (#86) instead of the SoundFont synth: the hits are scheduled at their song frames on the
/// audio thread (seeks and loops reposition, a stop lets the voices ring out).
/// </summary>
public sealed class KitTrack : IMixerSource
{
    private readonly VoicePool _pool = new();
    private volatile IKitVoices _voices;
    private KitHit[] _hits = [];
    private KitHit[]? _pending;
    private KitSounds? _sounds;
    private long _expected = long.MinValue;
    private int _cursor;
    private long _silentUntil = long.MinValue;

    public KitTrack() => _voices = _pool;

    /// <summary>A VST3 instrument (#110) that plays the song's drums instead of <see cref="Sounds"/>; null = the sounds.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public VstInstrument? Instrument
    {
        get => _instrument;
        set => (_instrument, _voices) = (value, value?.Voices ?? (IKitVoices)_pool);
    }

    private VstInstrument? _instrument;

    /// <summary>Hits before this song frame stay silent (the count-in before the start bar, #103).</summary>
    public long SilentUntil
    {
        get => Interlocked.Read(ref _silentUntil);
        set => Interlocked.Exchange(ref _silentUntil, value);
    }

    public KitSounds? Sounds
    {
        get => Volatile.Read(ref _sounds);
        set => Volatile.Write(ref _sounds, value);
    }

    /// <summary>The song's hits, sorted by frame (null = silent).</summary>
    public void Load(IEnumerable<KitHit>? hits) => Volatile.Write(ref _pending, hits?.OrderBy(h => h.Frame).ToArray() ?? []);

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        var voices = _voices;
        if (Interlocked.Exchange(ref _pending, null) is { } loaded)
        {
            _hits = loaded;
            _expected = long.MinValue;
            voices.Clear();
        }
        if (block.Playing)
        {
            if (block.SongFrame != _expected)
            {
                // A seek, a loop round or the start: from the first hit at or after the block.
                var index = Array.BinarySearch(_hits, new KitHit(block.SongFrame, -1, 0), Comparer<KitHit>.Create((a, b) => a.Frame.CompareTo(b.Frame)));
                _cursor = index < 0 ? ~index : index;
                while (_cursor > 0 && _hits[_cursor - 1].Frame >= block.SongFrame)
                    _cursor--;
            }
            var sounds = Sounds;
            var silentUntil = SilentUntil;
            var end = block.SongFrame + block.Frames;
            for (; _cursor < _hits.Length && _hits[_cursor].Frame < end; _cursor++)
            {
                var hit = _hits[_cursor];
                if (hit.Frame < silentUntil)
                    continue;
                var at = block.StreamFrame + (hit.Frame - block.SongFrame);
                if (hit.Stops >= 0)
                    voices.Stop(hit.Stops, -1, at);
                if (hit.Controller >= 0)
                    voices.Raw(0xB9, hit.Controller, hit.ControllerValue, at); // channel 10
                voices.Start(sounds, hit.Key, hit.Velocity, at);
            }
            _expected = end;
        }
        else
            _expected = long.MinValue;
        voices.Mix(stereo, block.StreamFrame, block.Frames);
    }
}
