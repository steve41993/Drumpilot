using Drumpilot.Core.Music;

namespace Drumpilot.Audio;

public enum ClickKind
{
    Accent,
    Beat,
    Subdivision,

    /// <summary>A spoken count-in number (<see cref="Click.Number"/>).</summary>
    Spoken,
}

/// <summary>One metronome sound at a tick; <paramref name="Number"/> is the beat in its bar (1-based), <paramref name="Bar"/> the played bar.</summary>
public readonly record struct Click(long Tick, ClickKind Kind, int Number, int Bar = 0);

/// <summary>A count-in sound at a song frame (count-ins are not part of the song's timeline, #103).</summary>
public readonly record struct FrameClick(long Frame, ClickKind Kind, int Number);

/// <summary>
/// The count-in in front of the start bar (#103): its own pre-roll at the start bar's tempo and time signature, from
/// <see cref="StartFrame"/> to <see cref="EndFrame"/> (the start bar). While it runs, the song's own clicks are silent.
/// </summary>
public sealed record CountIn(FrameClick[] Clicks, long StartFrame, long EndFrame, double BeatFrames, int BeatsPerBar)
{
    public static CountIn None(long startFrame) => new([], startFrame, startFrame, 1, 1);

    /// <summary>The count-in beat (1-based, counted per bar) and how far into it a song frame is, or null outside the count-in.</summary>
    public (int Beat, double Phase)? BeatAt(double frame)
    {
        if (frame < StartFrame || frame >= EndFrame)
            return null;
        var beats = (frame - StartFrame) / BeatFrames;
        var index = (int)beats;
        return (index % BeatsPerBar + 1, beats - index);
    }
}

/// <summary>A bar the metronome follows: where it starts and its time signature.</summary>
public readonly record struct MetronomeBar(long StartTick, TimeSignature TimeSignature);

/// <summary>The clicks of a song (#20): every bar with its own time signature; and the count-in (#103) in front of a start bar.</summary>
public static class MetronomeTrack
{
    public static IReadOnlyList<MetronomeBar> Bars(Timeline timeline, Song song) =>
        timeline.Measures.Select(pm => new MetronomeBar(pm.StartTick, song.Measures[pm.WrittenIndex].TimeSignature)).ToList();

    public static Click[] Build(IReadOnlyList<MetronomeBar> bars, MetronomeSettings settings)
    {
        var clicks = new List<Click>();
        if (settings.Enabled)
            for (var i = 0; i < bars.Count; i++)
                AddBar(clicks, bars[i], settings.Subdivision, i);
        return [.. clicks];
    }

    /// <summary>
    /// <paramref name="bars"/> bars of beats right before <paramref name="startFrame"/>, at <paramref name="bpm"/> (quarter notes per
    /// minute) in <paramref name="signature"/>: the tempo and metre of the bar playback starts from, whatever comes before it.
    /// </summary>
    public static CountIn BuildCountIn(int bars, TimeSignature signature, double bpm, long startFrame, int sampleRate, bool spoken)
    {
        var beatFrames = (double)signature.TicksPerBeat / Ticks.PerQuarter * 60 / bpm * sampleRate;
        var beats = Math.Clamp(bars, 0, 2) * signature.Numerator;
        var start = startFrame - (long)Math.Round(beats * beatFrames);
        var clicks = Enumerable.Range(0, beats).Select(i =>
        {
            var number = i % signature.Numerator + 1;
            var kind = spoken ? ClickKind.Spoken : number == 1 ? ClickKind.Accent : ClickKind.Beat;
            return new FrameClick(start + (long)Math.Round(i * beatFrames), kind, number);
        }).ToArray();
        return new CountIn(clicks, start, startFrame, beatFrames, signature.Numerator);
    }

    private static void AddBar(List<Click> clicks, MetronomeBar bar, Subdivision subdivision, int index)
    {
        var signature = bar.TimeSignature;
        var parts = subdivision switch
        {
            Subdivision.Eighths => 2,
            Subdivision.Triplets => 3,
            Subdivision.Sixteenths => 4,
            _ => 1,
        };
        // A subdivision is relative to a quarter note; beats of other lengths (e.g. 6/8) keep the same spacing.
        var step = Ticks.PerQuarter / parts;
        for (var beat = 0; beat < signature.Numerator; beat++)
        {
            var start = bar.StartTick + beat * signature.TicksPerBeat;
            clicks.Add(new Click(start, beat == 0 ? ClickKind.Accent : ClickKind.Beat, beat + 1, index));
            for (var tick = step; tick < signature.TicksPerBeat; tick += step)
                clicks.Add(new Click(start + tick, ClickKind.Subdivision, beat + 1, index));
        }
    }
}

/// <summary>The metronome's samples at one sample rate.</summary>
/// <param name="Spoken">The spoken numbers 1…n (index 0 = "one"); empty when the count-in is not spoken.</param>
public sealed record MetronomeSounds(int SampleRate, float[] Accent, float[] Beat, float[][] Spoken)
{
    /// <summary>
    /// Builds the sounds of the settings. A custom WAV that cannot be read falls back to the built-in click. The spoken numbers
    /// come from the Windows speech synthesizer and take a moment: call this off the UI thread.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static MetronomeSounds Create(MetronomeSettings settings, int sampleRate, int maxBeats = 12) => new(sampleRate,
        Sound(settings.AccentSound, settings.CustomAccentPath, ClickSound.ClickHigh, sampleRate),
        Sound(settings.Sound, settings.CustomSoundPath, ClickSound.Click, sampleRate),
        settings.SpokenCountIn ? SpokenNumbers.Render(maxBeats, sampleRate) : []);

    /// <summary>Built-in sounds only (no speech, no files).</summary>
    public static MetronomeSounds BuiltIn(MetronomeSettings settings, int sampleRate) => new(sampleRate,
        ClickSounds.Render(settings.AccentSound == ClickSound.Custom ? ClickSound.ClickHigh : settings.AccentSound, sampleRate),
        ClickSounds.Render(settings.Sound == ClickSound.Custom ? ClickSound.Click : settings.Sound, sampleRate), []);

    private static float[] Sound(ClickSound sound, string? path, ClickSound fallback, int sampleRate)
    {
        if (sound != ClickSound.Custom)
            return ClickSounds.Render(sound, sampleRate);
        try
        {
            return path is null ? ClickSounds.Render(fallback, sampleRate) : ClickSounds.Load(path, sampleRate);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or ArgumentException)
        {
            return ClickSounds.Render(fallback, sampleRate);
        }
    }
}

/// <summary>What the metronome plays: the clicks of a song with the sounds, and the count-in of this play. Immutable.</summary>
public sealed record MetronomeProgram(Click[] Clicks, MetronomeSounds Sounds, CountIn? CountIn = null)
{
    public const float BeatGain = 0.75f;
    public const float SubdivisionGain = 0.4f;
}

/// <summary>
/// The sample-accurate metronome (#20): every click starts at the exact frame of its tick on the transport's tempo map
/// (spike #5 measured 0 samples deviation). Runs on the audio thread; a new program or a jump in song time restarts the
/// schedule, sounding clicks keep ringing across buffers.
/// </summary>
public sealed class MetronomeSource : IMixerSource
{
    private const int MaxVoices = 16;
    private readonly float[]?[] _voiceSample = new float[MaxVoices][];
    private readonly int[] _voicePosition = new int[MaxVoices];
    private readonly float[] _voiceGain = new float[MaxVoices];
    private MetronomeProgram? _program;
    private MetronomeProgram? _scheduled;
    private TempoMap? _scheduledMap;
    private long _expectedFrame = long.MinValue;
    private bool _countInOver;
    private int _cursor;

    public MetronomeProgram? Program
    {
        get => Volatile.Read(ref _program);
        set => Volatile.Write(ref _program, value);
    }

    private bool[]? _silentBars;
    private int _beatMask;
    private int _latchedBar = -1;
    private bool _barSilent;

    /// <summary>
    /// Gap click (#44): the played bars whose clicks are silent (by <see cref="Click.Bar"/>); null = none. An entry is read at the
    /// bar's first click and holds for that bar, so the play view can decide the next round of a one-bar loop while it plays.
    /// </summary>
    public bool[]? SilentBars
    {
        get => Volatile.Read(ref _silentBars);
        set => Volatile.Write(ref _silentBars, value);
    }

    /// <summary>Gap click by beats (#44): bit n − 1 set = beat n clicks (with its subdivisions); 0 = every beat.</summary>
    public int BeatMask
    {
        get => Volatile.Read(ref _beatMask);
        set => Volatile.Write(ref _beatMask, value);
    }

    private bool Silent(in Click click)
    {
        if (click.Kind == ClickKind.Accent || click.Bar != _latchedBar)
        {
            _latchedBar = click.Bar;
            _barSilent = SilentBars is { } silent && click.Bar < silent.Length && silent[click.Bar];
        }
        var mask = BeatMask;
        return _barSilent || (mask != 0 && (mask & (1 << ((click.Number - 1) & 31))) == 0);
    }

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        var program = Program;
        if (!block.Playing || program is null)
        {
            _expectedFrame = long.MinValue;
            Array.Clear(_voiceSample);
            return;
        }
        var start = block.SongFrame;
        var end = start + block.Frames;
        if (start != _expectedFrame || program != _scheduled || block.TempoMap != _scheduledMap)
        {
            // Jumped (seek, start, new song or tempo): find the first click at or after this buffer.
            if (program != _scheduled)
                _countInOver = false;
            _scheduled = program;
            _scheduledMap = block.TempoMap;
            var tick = block.TempoMap.ToTicks((double)start / block.SampleRate);
            _cursor = LowerBound(program.Clicks, (long)Math.Ceiling(tick) - 1);
            while (_cursor < program.Clicks.Length && FrameOf(program.Clicks[_cursor], block) < start)
                _cursor++;
            if (!block.FollowsLoopEnd(_expectedFrame))
                Array.Clear(_voiceSample); // a loop going round keeps the last click ringing
        }
        _expectedFrame = end;
        var sounds = program.Sounds;

        // The count-in (#103) has its own frames; until it is over the song's clicks under it are silent.
        var countIn = _countInOver ? null : program.CountIn;
        if (countIn is not null)
            foreach (var click in countIn.Clicks)
                if (click.Frame >= start && click.Frame < end)
                    Play(sounds, click.Kind, click.Number, (int)(click.Frame - start));

        for (; _cursor < program.Clicks.Length; _cursor++)
        {
            var click = program.Clicks[_cursor];
            var frame = FrameOf(click, block);
            if (frame >= end)
                break;
            if (countIn is not null && frame < countIn.EndFrame)
                continue;
            if (Silent(click))
                continue;
            Play(sounds, click.Kind, click.Number, (int)(frame - start));
        }
        if (countIn is not null && end >= countIn.EndFrame)
            _countInOver = true; // later jumps back (loop, previous bar) play the song's clicks
        Render(stereo);
    }

    private void Play(MetronomeSounds sounds, ClickKind kind, int number, int offset)
    {
        var (sample, gain) = kind switch
        {
            ClickKind.Accent => (sounds.Accent, 1f),
            ClickKind.Beat => (sounds.Beat, MetronomeProgram.BeatGain),
            ClickKind.Subdivision => (sounds.Beat, MetronomeProgram.SubdivisionGain),
            _ =>(sounds.Spoken.Length == 0 ? (number == 1 ? sounds.Accent : sounds.Beat) : sounds.Spoken[(number - 1) % sounds.Spoken.Length], 1f),
        };
        Start(sample, gain, offset);
    }

    private static long FrameOf(Click click, in MixBlock block) =>
        (long)Math.Round(block.TempoMap.ToSeconds(click.Tick) * block.SampleRate);

    private static int LowerBound(Click[] clicks, long tick)
    {
        int low = 0, high = clicks.Length;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (clicks[mid].Tick < tick)
                low = mid + 1;
            else
                high = mid;
        }
        return low;
    }

    // A voice starts mid-buffer with a negative position: it stays silent for the first |position| frames.
    private void Start(float[] sample, float gain, int offset)
    {
        var slot = Array.FindIndex(_voiceSample, s => s is null);
        if (slot < 0)
            slot = 0; // 16 clicks ringing at once: drop the oldest
        _voiceSample[slot] = sample;
        _voicePosition[slot] = -offset;
        _voiceGain[slot] = gain;
    }

    private void Render(Span<float> stereo)
    {
        var frames = stereo.Length / 2;
        for (var v = 0; v < MaxVoices; v++)
        {
            if (_voiceSample[v] is not { } sample)
                continue;
            var position = _voicePosition[v];
            var gain = _voiceGain[v];
            for (var i = Math.Max(0, -position); i < frames; i++)
            {
                var index = position + i;
                if (index >= sample.Length)
                    break;
                var value = sample[index] * gain;
                stereo[2 * i] += value;
                stereo[2 * i + 1] += value;
            }
            _voicePosition[v] = position + frames;
            if (_voicePosition[v] >= sample.Length)
                _voiceSample[v] = null;
        }
    }
}
