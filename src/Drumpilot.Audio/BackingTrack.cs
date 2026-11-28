using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Drumpilot.Audio;

/// <summary>
/// A song's backing track (#63): an audio file decoded once to stereo floats at the engine's rate, played in step with the transport.
/// Song frame 0 (the song's first beat at the practice tempo of 100 %) plays the audio frame <see cref="OffsetMs"/> into the file, so
/// seeks, loops and the count-in follow the song position (the count-in plays the audio before the song, if there is some).
/// </summary>
public sealed class BackingTrack : IMixerSource
{
    private readonly float[] _samples;
    private readonly float[]? _drumless;
    private long _offsetFrames;
    private volatile bool _silent;
    private volatile float _drumLevel = 1;

    /// <param name="drumless">The same recording without its drums (#157), sample-aligned with <paramref name="samples"/>; null = none.</param>
    public BackingTrack(float[] samples, int sampleRate, float[]? drumless = null)
    {
        _samples = samples;
        SampleRate = sampleRate;
        if (drumless is not null && drumless.Length != samples.Length)
            Array.Resize(ref drumless, samples.Length); // a frame more or less from resampling
        _drumless = drumless;
    }

    /// <summary>The recording has a drumless version (#157): <see cref="DrumLevel"/> blends between it and the recording.</summary>
    public bool HasDrumless => _drumless is not null;

    /// <summary>
    /// The recording's drums alone (#180): the recording less its drumless version, at the file's tempo; the recording itself when
    /// there is no drumless version. What the alignment analysis listens to.
    /// </summary>
    public float[] Drums()
    {
        if (_drumless is not { } drumless)
            return [.. _samples];
        var drums = new float[_samples.Length];
        for (var i = 0; i < drums.Length; i++)
            drums[i] = _samples[i] - (i < drumless.Length ? drumless[i] : 0);
        return drums;
    }

    /// <summary>Only the recording's drums (#158): the recording less its drumless version; without one, the recording.</summary>
    public bool DrumsOnly
    {
        get => _drumsOnly;
        set => _drumsOnly = value;
    }

    private volatile bool _drumsOnly;

    /// <summary>
    /// How much of the recording's own drums plays, 0–1 (#157): <c>level × recording + (1 − level) × drumless</c>, because the
    /// recording is its drums plus the drumless version. 1 (the recording as it is) without a drumless version.
    /// </summary>
    public float DrumLevel
    {
        get => _drumLevel;
        set => _drumLevel = Math.Clamp(value, 0, 1);
    }

    public int SampleRate { get; }

    public long Frames => _samples.Length / 2;

    public TimeSpan Duration => TimeSpan.FromSeconds((double)Frames / SampleRate);

    /// <summary>Where the song starts in the audio, in ms (#64): positive = the audio has a lead-in before the song.</summary>
    public double OffsetMs
    {
        get => Interlocked.Read(ref _offsetFrames) * 1000.0 / SampleRate;
        set => Interlocked.Exchange(ref _offsetFrames, (long)Math.Round(value * SampleRate / 1000));
    }

    /// <summary>Keeps the track silent, e.g. at a practice tempo it cannot follow yet (#65).</summary>
    public bool Silent
    {
        get => _silent;
        set => _silent = value;
    }

    /// <summary>The samples of the decoded file (interleaved L/R), for the waveform of the alignment (#64).</summary>
    public ReadOnlySpan<float> Samples => _samples;

    /// <summary>
    /// Decodes an audio file (MP3, WAV, FLAC, M4A/AAC, and OGG where Windows has its extension) to stereo at
    /// <paramref name="sampleRate"/>. Takes a moment: call it off the UI thread.
    /// </summary>
    /// <exception cref="InvalidDataException">The file cannot be decoded.</exception>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static BackingTrack Decode(string path, int sampleRate)
    {
        try
        {
            using var reader = new MediaFoundationReader(path);
            ISampleProvider provider = reader.ToSampleProvider();
            if (provider.WaveFormat.SampleRate != sampleRate)
                provider = new WdlResamplingSampleProvider(provider, sampleRate);
            var channels = provider.WaveFormat.Channels;
            var samples = new List<float>((int)Math.Min(int.MaxValue / 2, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign) * 2 * sampleRate / reader.WaveFormat.SampleRate + 4096));
            var buffer = new float[4096 * channels];
            int read;
            while ((read = provider.Read(buffer.AsSpan())) > 0)
                for (var i = 0; i + channels <= read; i += channels)
                {
                    samples.Add(buffer[i]);
                    samples.Add(channels > 1 ? buffer[i + 1] : buffer[i]); // mono plays on both sides; more channels: the front pair
                }
            return new BackingTrack([.. samples], sampleRate);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or IOException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} cannot be played: {e.Message}", e);
        }
    }

    /// <summary>
    /// The recording and its drumless version (#157) at <paramref name="sampleRate"/>, sample-aligned: both are decoded to 44.1 kHz
    /// (where the drumless version was made) and resampled the same way. Without a readable drumless file, the recording alone.
    /// </summary>
    /// <exception cref="InvalidDataException">The recording cannot be decoded.</exception>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static BackingTrack Decode(string path, int sampleRate, string? drumlessPath)
    {
        if (drumlessPath is null)
            return Decode(path, sampleRate);
        const int separated = 44100;
        var original = Decode(path, separated)._samples;
        float[] drumless;
        try
        {
            drumless = Decode(drumlessPath, separated)._samples;
        }
        catch (InvalidDataException)
        {
            return Decode(path, sampleRate); // the drumless file is damaged or gone: the recording plays as it is
        }
        if (sampleRate != separated)
            (original, drumless) = (Resample(original, separated, sampleRate), Resample(drumless, separated, sampleRate));
        return new BackingTrack(original, sampleRate, drumless);
    }

    // Interleaved stereo from one rate to another (the same resampler as the decoding).
    private static float[] Resample(float[] stereo, int from, int to)
    {
        var provider = new WdlResamplingSampleProvider(new ArraySource(stereo, from), to);
        var output = new List<float>((int)Math.Min(int.MaxValue / 2, (long)stereo.Length * to / from + 8192));
        var buffer = new float[2 * 8192];
        int read;
        while ((read = provider.Read(buffer.AsSpan())) > 0)
            output.AddRange(buffer.AsSpan(0, read));
        return [.. output];
    }

    private sealed class ArraySource(float[] data, int rate) : ISampleProvider
    {
        private int _position;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);

        public int Read(Span<float> buffer)
        {
            var count = Math.Min(buffer.Length, data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }

    // The audio that plays and the tempo it was stretched to (#65): the decoded file at 1, or a stretched copy.
    private sealed record Playing(float[] Samples, double Factor, float[]? Drumless);

    private Playing? _playing;
    private volatile bool _preparing;

    /// <summary>The practice tempo the playing audio was stretched to (1 = the file as it is, #65).</summary>
    public double Factor => (Volatile.Read(ref _playing) ?? new Playing(_samples, 1, _drumless)).Factor;

    /// <summary>A stretched copy is being made for a new tempo: silent until <see cref="Use"/> (#65).</summary>
    public bool Preparing
    {
        get => _preparing;
        set => _preparing = value;
    }

    /// <summary>
    /// Plays <paramref name="samples"/>, the file stretched to <paramref name="factor"/> (the practice tempo), from now on, and
    /// <paramref name="drumless"/>, its drumless version stretched the same way (#157).
    /// </summary>
    public void Use(float[] samples, double factor, float[]? drumless = null)
    {
        if (drumless is not null && drumless.Length != samples.Length)
            Array.Resize(ref drumless, samples.Length);
        Volatile.Write(ref _playing, Math.Abs(factor - 1) < 1e-9 ? null : new Playing(samples, factor, drumless));
        _preparing = false;
    }

    /// <summary>
    /// The decoded file at another tempo without changing its pitch (#65, SoundTouch): <paramref name="tempo"/> 0.5 plays half as
    /// fast. Uses every core (#190: about a second for a 4-minute song); <paramref name="progress"/> gets the share done (0–1).
    /// Call it off the UI and audio threads.
    /// </summary>
    public float[] Stretch(double tempo, IProgress<double>? progress = null, CancellationToken cancel = default) =>
        Stretch(_samples, tempo, progress, cancel);

    /// <summary>The drumless version at another tempo (#157), stretched exactly as <see cref="Stretch(double, IProgress{double}, CancellationToken)"/>;
    /// null without one.</summary>
    public float[]? StretchDrumless(double tempo, IProgress<double>? progress = null, CancellationToken cancel = default) =>
        _drumless is null ? null : Stretch(_drumless, tempo, progress, cancel);

    /// <summary>
    /// #190: the file is cut into segments stretched in parallel. Each starts a second early (that output is dropped, so SoundTouch
    /// has settled) and runs 20 ms past its end, which is crossfaded into the next; every segment lands at its exact place, its
    /// start divided by the tempo. Measured on a 4-minute song against one pass: the same length and every beat within SoundTouch's
    /// own jitter (mean ≤ 0.2 ms), 3.5–4 times faster on 8 cores.
    /// </summary>
    private float[] Stretch(float[] source, double tempo, IProgress<double>? progress, CancellationToken cancel)
    {
        var frames = source.Length / 2;
        var preRoll = SampleRate;      // input frames before a segment, output dropped
        var fade = SampleRate / 50;    // output frames crossfaded at a join
        // What stays early grows as the tempo drops (≈ 14 ms × (1 / tempo − 1), measured 25–90 %): that much silence in front. Only
        // the first segment has it; the others start after their pre-roll, on time.
        var lead = tempo < 1 ? (int)Math.Round(0.014 * (1 / tempo - 1) * SampleRate) : 0;
        var parts = (int)Math.Clamp(Math.Min(Environment.ProcessorCount, frames / (10L * SampleRate)), 1, 8); // ≥ 10 s each
        var bounds = Enumerable.Range(0, parts + 1).Select(i => (long)frames * i / parts).ToArray();
        var total = lead + (int)Math.Round(frames / tempo);
        var done = 0L;
        var pieces = new float[parts][];
        Parallel.For(0, parts, new ParallelOptions { CancellationToken = cancel }, k =>
        {
            var from = Math.Max(0, bounds[k] - preRoll);
            var until = Math.Min(frames, bounds[k + 1] + (long)Math.Ceiling(fade * tempo) + SampleRate / 10);
            // Only each segment's own frames count (not its pre-roll or tail), so the whole adds up to 100 %.
            var output = Run(source, tempo, from, until, bounds[k], bounds[k + 1] - bounds[k],
                advanced => progress?.Report((double)Interlocked.Add(ref done, advanced) / frames), cancel);
            var skip = k == 0 ? -lead : (int)Math.Round((bounds[k] - from) / tempo);
            var length = (int)Math.Round((bounds[k + 1] - bounds[k]) / tempo) + (k < parts - 1 ? fade : 0) + (k == 0 ? lead : 0);
            var piece = new float[2 * length];
            for (var i = 0; i < length; i++)
            {
                var j = i + skip;
                if (j >= 0 && 2 * j + 1 < output.Length)
                {
                    piece[2 * i] = output[2 * j];
                    piece[2 * i + 1] = output[2 * j + 1];
                }
            }
            pieces[k] = piece;
        });
        var result = new float[2 * total];
        for (var k = 0; k < parts; k++)
        {
            var at = k == 0 ? 0 : lead + (int)Math.Round(bounds[k] / tempo);
            var piece = pieces[k];
            for (var i = 0; i < piece.Length / 2 && at + i < total; i++)
            {
                var w = k > 0 && i < fade ? i / (float)fade : 1f; // fades in over what the previous segment fades out
                result[2 * (at + i)] = result[2 * (at + i)] * (1 - w) + piece[2 * i] * w;
                result[2 * (at + i) + 1] = result[2 * (at + i) + 1] * (1 - w) + piece[2 * i + 1] * w;
            }
        }
        return result;
    }

    // One SoundTouch pass over source frames [from, until); reports how many of the frames [ownStart, ownStart + ownLength) it read.
    private float[] Run(float[] source, double tempo, long from, long until, long ownStart, long ownLength, Action<long> advanced,
        CancellationToken cancel)
    {
        var processor = new SoundTouch.SoundTouchProcessor { Channels = 2, SampleRate = SampleRate, Tempo = tempo };
        // Short windows keep the beats where they belong (measured with clicks in a tone: SoundTouch's defaults put them up to
        // 77 ms early at half tempo, these ≈ 12 ms); the sound gets a little rougher, timing matters more here.
        processor.SetSetting(SoundTouch.SettingId.SequenceDurationMs, 20);
        processor.SetSetting(SoundTouch.SettingId.SeekWindowDurationMs, 8);
        processor.SetSetting(SoundTouch.SettingId.OverlapDurationMs, 4);
        var output = new float[2 * ((long)Math.Ceiling((until - from) / tempo) + 16384)];
        var written = 0;
        var received = new float[2 * 8192];
        void Drain()
        {
            int got;
            while ((got = processor.ReceiveSamples(received, received.Length / 2)) > 0)
            {
                if (written + 2 * got > output.Length)
                    Array.Resize(ref output, output.Length + 2 * Math.Max(got, 16384));
                received.AsSpan(0, 2 * got).CopyTo(output.AsSpan(written));
                written += 2 * got;
            }
        }
        const int Chunk = 16384;
        var reported = 0L;
        for (var frame = from; frame < until; frame += Chunk)
        {
            cancel.ThrowIfCancellationRequested();
            var count = (int)Math.Min(Chunk, until - frame);
            processor.PutSamples(source.AsSpan((int)(2 * frame), 2 * count), count);
            Drain();
            var own = Math.Clamp(frame + count - ownStart, 0, ownLength);
            if (own > reported)
                advanced(own - reported);
            reported = own;
        }
        processor.Flush();
        Drain();
        Array.Resize(ref output, written);
        return output;
    }

    /// <summary>
    /// The recording's drums alone as a mixer source of their own (#166: independent of the rest of the recording, with its own
    /// volume, mute and solo): the recording less its drumless version, in step with the track (offset, stretched copy, silence).
    /// Silent without a drumless version.
    /// </summary>
    public IMixerSource DrumsPart => _drumsPart ??= new DrumsSource(this);

    private DrumsSource? _drumsPart;

    private sealed class DrumsSource(BackingTrack track) : IMixerSource
    {
        public void Mix(Span<float> stereo, in MixBlock block)
        {
            if (!block.Playing || track._silent || track._preparing)
                return;
            var playing = Volatile.Read(ref track._playing);
            var samples = playing?.Samples ?? track._samples;
            var drumless = playing is null ? track._drumless : playing.Drumless;
            if (drumless is null || drumless.Length != samples.Length)
                return;
            var factor = playing?.Factor ?? 1;
            var start = block.SongFrame + (long)Math.Round(Interlocked.Read(ref track._offsetFrames) / factor);
            var frames = samples.Length / 2;
            for (var i = 0; i < block.Frames; i++)
            {
                var frame = start + i;
                if (frame < 0)
                    continue;
                if (frame >= frames)
                    break;
                stereo[2 * i] += samples[2 * frame] - drumless[2 * frame];
                stereo[2 * i + 1] += samples[2 * frame + 1] - drumless[2 * frame + 1];
            }
        }
    }

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        if (!block.Playing || _silent || _preparing)
            return;
        // Song frame f at the practice tempo k plays the file's frame f·k + offset, which is frame f + offset / k of the copy stretched to k.
        var playing = Volatile.Read(ref _playing);
        var samples = playing?.Samples ?? _samples;
        var drumless = playing is null ? _drumless : playing.Drumless;
        var level = _drumLevel;
        var aligned = drumless is not null && drumless.Length == samples.Length;
        var drumsOnly = aligned && _drumsOnly;
        var blend = aligned && !drumsOnly && level < 0.999f;
        var factor = playing?.Factor ?? 1;
        var start = block.SongFrame + (long)Math.Round(Interlocked.Read(ref _offsetFrames) / factor);
        var frames = samples.Length / 2;
        for (var i = 0; i < block.Frames; i++)
        {
            var frame = start + i;
            if (frame < 0)
                continue;
            if (frame >= frames)
                break;
            if (drumsOnly)
            {
                // #158: the recording is its drums plus the drumless version.
                stereo[2 * i] += samples[2 * frame] - drumless![2 * frame];
                stereo[2 * i + 1] += samples[2 * frame + 1] - drumless[2 * frame + 1];
                continue;
            }
            if (blend)
            {
                // #157: level × recording + (1 − level) × drumless.
                var (l, r) = (drumless![2 * frame], drumless[2 * frame + 1]);
                stereo[2 * i] += l + level * (samples[2 * frame] - l);
                stereo[2 * i + 1] += r + level * (samples[2 * frame + 1] - r);
                continue;
            }
            stereo[2 * i] += samples[2 * frame];
            stereo[2 * i + 1] += samples[2 * frame + 1];
        }
    }
}
