using AlphaTab.Core.EcmaScript;
using AlphaTab.Midi;
using AlphaTab.Synth;
using Drumpilot.Core.Music;

namespace Drumpilot.Audio;

/// <summary>
/// Reference playback of the drum part through a SoundFont (#21, spike #7). A feeder thread renders ahead with alphaTab's
/// streaming exporter into a <see cref="SampleRing"/>; the audio thread only copies. The exporter starts at any tick, so the
/// ring always holds audio for a known song frame: after a seek, a new song or a jump the audio thread asks for a new
/// segment and the feeder answers with the ring position where it starts. Before tick 0 (count-in) the segment is silence.
/// </summary>
public sealed class DrumPlayback : IMixerSource, IDisposable
{
    private const double ChunkMilliseconds = 20;

    private readonly int _sampleRate;
    private readonly byte[] _soundFont;
    private readonly SampleRing _ring;
    private readonly long _lead; // frames a segment requested while playing starts ahead, so the feeder can catch up
    private readonly Thread _feeder;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _running = true;
    private long _silentUntil = long.MinValue;
    private int _silenceVersion;
    private Song? _loaded;
    private Loaded? _current;
    private int _version; // counts on over a null load: a version is never given twice

    // Audio thread → feeder.
    private long _requestFrame;
    private long _requestLoopStart;
    private long _requestLoopEnd;
    private int _requestGeneration;

    // Feeder → audio thread: the segment for request _ackGeneration starts at ring position _ackPosition with song frame _ackFrame.
    private long _ackPosition;
    private long _ackFrame;
    private int _ackGeneration = -1;

    // Audio thread only.
    private int _seenVersion = -1;
    private int _seenSilence;
    private bool _synced;
    private long _nextFrame;
    private long _lastEnd = long.MinValue;
    private (long Start, long End) _seenLoop;
    private long _underruns;

    private sealed record Loaded(MidiFile Midi, long EndTick, TempoMap TempoMap, int Version);

    public DrumPlayback(int sampleRate, byte[] soundFont, double bufferSeconds = 2)
    {
        _sampleRate = sampleRate;
        _soundFont = soundFont;
        _ring = new SampleRing(2 * (int)(sampleRate * bufferSeconds));
        _lead = sampleRate / 6;
        _feeder = new Thread(Feed) { IsBackground = true, Name = "drum-synth", Priority = ThreadPriority.AboveNormal };
        _feeder.Start();
    }

    public int SampleRate => _sampleRate;

    /// <summary>
    /// The feeder has rendered the position <see cref="Mix"/> asked for and <see cref="BufferedFrames"/> of it are ready (read on the
    /// audio thread; tests mix on their own thread and wait for it instead of sleeping, #125).
    /// </summary>
    public bool IsPrepared => _synced;

    /// <summary>Frames rendered ahead and not mixed yet.</summary>
    public long BufferedFrames => _ring.Available / 2;

    /// <summary>Buffers that found the ring short (the feeder fell behind).</summary>
    public long Underruns => Interlocked.Read(ref _underruns);

    /// <summary>The song whose drums play (null = silent). The transport must use <paramref name="tempoMap"/>, which the MIDI follows.</summary>
    public void Load(Song? song, Timeline? timeline, TempoMap tempoMap, Notation.DrumKitLayout kit)
    {
        _loaded = song;
        LoadMidi(song is null || timeline is null ? null : DrumMidi.Build(song, timeline, tempoMap, kit), timeline?.TotalTicks ?? 0, tempoMap);
    }

    /// <summary>
    /// Plays any MIDI on the transport's ticks (#62: the other instruments of a song, on a second instance). The transport must use
    /// <paramref name="tempoMap"/>; null = silent. A new MIDI while playing goes on at the current position.
    /// </summary>
    public void LoadMidi(MidiFile? midi, long endTick, TempoMap? tempoMap)
    {
        // Counted on through a null load (#233): starting again at 1, a new song's MIDI looked like the one already playing, and the
        // feeder went on with the old song's.
        var version = ++_version;
        Volatile.Write(ref _current, midi is null || tempoMap is null ? null : new Loaded(midi, endTick, tempoMap, version));
        _wake.Set();
    }

    public Song? Song => _loaded;

    /// <summary>
    /// Keeps the drums silent before this song frame, e.g. during a count-in in front of bar 5 (the bars before it are not played).
    /// With <paramref name="restart"/> the next buffer asks for a new segment; without, only later segments (seeks) see it, so clearing
    /// it once the count-in is over causes no gap.
    /// </summary>
    public void SetSilentUntil(long frame, bool restart)
    {
        Volatile.Write(ref _silentUntil, frame);
        if (restart)
            Interlocked.Increment(ref _silenceVersion);
        _wake.Set();
    }

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        var loaded = Volatile.Read(ref _current);
        if (loaded is null)
            return;
        var desired = block.SongFrame;
        var frames = block.Frames;
        // The loop going round is not a jump: the feeder already rendered the loop start after the loop end.
        var jumped = block.Playing && _lastEnd != long.MinValue && desired != _lastEnd && !block.FollowsLoopEnd(_lastEnd);
        // Play starting somewhere else than the position prepared while stopped is a jump too: the transport seeks and plays at
        // once, often without a stopped block at the new position. Without this the band (which gets no SetSilentUntil) stayed
        // silent from the count-in to where playback had last stopped, e.g. a run played again after its summary.
        if (block.Playing && _lastEnd == long.MinValue && desired != Volatile.Read(ref _requestFrame))
            jumped = true;
        _lastEnd = block.Playing ? desired + frames : long.MinValue;
        var silenceVersion = Volatile.Read(ref _silenceVersion);
        var loop = (block.LoopStart, block.LoopEnd);
        if (loaded.Version != _seenVersion || silenceVersion != _seenSilence || loop != _seenLoop || jumped)
        {
            _seenVersion = loaded.Version;
            _seenSilence = silenceVersion;
            _seenLoop = loop;
            Request(block.Playing ? desired + _lead : desired, block);
        }
        if (!_synced && Volatile.Read(ref _ackGeneration) == _requestGeneration)
        {
            _ring.SkipTo(Volatile.Read(ref _ackPosition)); // drops what was rendered for the previous segment
            _nextFrame = Volatile.Read(ref _ackFrame);
            _synced = true;
        }
        if (!_synced)
            return;
        if (!block.Playing)
        {
            // Stopped somewhere else than the ring is: prepare that position, so Play starts at once.
            if (desired != _nextFrame)
                Request(desired, block);
            return;
        }
        if (desired > _nextFrame)
        {
            // Late (the segment was requested with a lead that ran out): skip what is past.
            var skip = 2 * (desired - _nextFrame);
            if (skip > _ring.Available)
            {
                Request(desired + _lead, block);
                return;
            }
            _ring.Discard((int)skip);
            _nextFrame = desired;
        }
        var offset = (int)Math.Min(_nextFrame - desired, frames); // the segment starts later in this buffer (or later still)
        if (offset == frames)
            return;
        var target = stereo[(2 * offset)..];
        Span<float> chunk = stackalloc float[256];
        var done = 0;
        while (done < target.Length)
        {
            var part = chunk[..Math.Min(chunk.Length, target.Length - done)];
            var got = _ring.Read(part);
            for (var i = 0; i < got; i++)
                target[done + i] += part[i];
            done += got;
            if (got < part.Length)
            {
                Interlocked.Increment(ref _underruns);
                break;
            }
        }
        _nextFrame += done / 2;
        if (block.IsLooping && _nextFrame == block.LoopEnd)
            _nextFrame = block.LoopStart;
    }

    private void Request(long frame, in MixBlock block)
    {
        if (block.IsLooping && block.SongFrame < block.LoopEnd && frame >= block.LoopEnd)
            frame = block.LoopStart + (frame - block.LoopEnd) % (block.LoopEnd - block.LoopStart); // the lead runs into the next round
        Volatile.Write(ref _requestFrame, frame);
        Volatile.Write(ref _requestLoopStart, block.LoopStart);
        Volatile.Write(ref _requestLoopEnd, block.LoopEnd);
        Volatile.Write(ref _requestGeneration, _requestGeneration + 1);
        _synced = false;
        _wake.Set();
    }

    private void Feed()
    {
        var handled = -1;
        AlphaSynthAudioExporter? exporter = null;
        (AlphaSynthAudioExporter Exporter, int Version)? spare = null;
        // #225: one buffer for the rendered chunks, reused (a new array for every 20 ms chunk was most of the garbage while playing).
        var pending = new float[2 * 4096];
        var pendingLength = 0;
        var pendingOffset = 0;
        long silence = 0; // samples of silence to write before the exporter's audio
        long renderFrame = 0; // song frame of the next sample written
        long loopStart = 0, loopEnd = 0;
        var zeros = new float[2048];

        // Starts the exporter at a song frame (the spare one if it fits: creating one parses the SoundFont).
        AlphaSynthAudioExporter Start(Loaded loaded, long frame)
        {
            var started = spare is { } s && s.Version == loaded.Version ? s.Exporter : CreateExporter(loaded);
            spare = null;
            started.LimitExport(new PlaybackRange { StartTick = loaded.TempoMap.ToTicks((double)frame / _sampleRate), EndTick = loaded.EndTick });
            return started;
        }

        // Writes what fits, but never past the loop end: there the next round starts at the loop start (#23).
        int Write(ReadOnlySpan<float> samples, Loaded? loaded)
        {
            if (loopEnd > loopStart && renderFrame < loopEnd)
                samples = samples[..(int)Math.Min(samples.Length, 2 * (loopEnd - renderFrame))];
            var written = _ring.Write(samples);
            renderFrame += written / 2;
            if (loopEnd > loopStart && renderFrame == loopEnd && loaded is not null)
            {
                exporter = Start(loaded, loopStart);
                renderFrame = loopStart;
                pendingLength = 0;
                pendingOffset = 0;
                silence = 0;
                return -1; // the rest of the input belongs to the previous round
            }
            return written;
        }

        while (_running)
        {
            // The request first: it is made after its MIDI was loaded, so the MIDI read after it is never an older one.
            var generation = Volatile.Read(ref _requestGeneration);
            var loaded = Volatile.Read(ref _current);
            if (generation != handled)
            {
                handled = generation;
                var frame = Volatile.Read(ref _requestFrame);
                loopStart = Volatile.Read(ref _requestLoopStart);
                loopEnd = Volatile.Read(ref _requestLoopEnd);
                if (frame >= loopEnd)
                    loopStart = loopEnd = 0; // starting behind the loop: the transport does not loop either
                exporter = null;
                pendingLength = 0;
                pendingOffset = 0;
                renderFrame = frame;
                var exportFrom = Math.Max(Math.Max(0, frame), Volatile.Read(ref _silentUntil));
                silence = 2 * (exportFrom - frame);
                if (loaded is not null)
                    exporter = Start(loaded, exportFrom);
                Volatile.Write(ref _ackPosition, _ring.WrittenTotal);
                Volatile.Write(ref _ackFrame, frame);
                Volatile.Write(ref _ackGeneration, generation);
            }

            if (_ring.Free < zeros.Length)
            {
                // Full: prepare the next seek's (or loop round's) exporter while waiting.
                if (loaded is not null && spare?.Version != loaded.Version)
                    spare = (CreateExporter(loaded), loaded.Version);
                else
                    _wake.WaitOne(5);
                continue;
            }
            if (silence > 0)
            {
                var written = Write(zeros.AsSpan(0, (int)Math.Min(silence, zeros.Length)), loaded);
                if (written > 0)
                    silence -= written;
                continue;
            }
            if (pendingOffset < pendingLength)
            {
                var written = Write(pending.AsSpan(pendingOffset, pendingLength - pendingOffset), loaded);
                if (written > 0)
                    pendingOffset += written;
                continue;
            }
            if (exporter is not null)
            {
                var chunk = exporter.Render(ChunkMilliseconds);
                if (chunk is null || chunk.Samples.Length == 0)
                    exporter = null; // the end: silence from here
                else
                {
                    // Copied by index: alphaTab's Float32Array has no span, and spreading it enumerates into a growing list.
                    var samples = chunk.Samples;
                    var length = (int)samples.Length;
                    if (pending.Length < length)
                        pending = new float[length];
                    for (var i = 0; i < length; i++)
                        pending[i] = (float)samples[i];
                    pendingLength = length;
                    pendingOffset = 0;
                }
                continue;
            }
            if (loaded is not null)
                Write(zeros, loaded); // after the end: silence keeps the ring filled (and a loop ending here goes round)
            else
                _wake.WaitOne(20);
        }
    }

    // Order matters (found in #21): the SoundFont is loaded after Setup, the range is set after that.
    private AlphaSynthAudioExporter CreateExporter(Loaded loaded)
    {
        var exporter = new AlphaSynthAudioExporter(new AudioExportOptions { SampleRate = _sampleRate });
        exporter.LoadMidiFile(loaded.Midi);
        exporter.Setup();
        exporter.LoadSoundFont(new Uint8Array(_soundFont));
        return exporter;
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        _feeder.Join(TimeSpan.FromSeconds(1));
        _wake.Dispose();
    }
}
