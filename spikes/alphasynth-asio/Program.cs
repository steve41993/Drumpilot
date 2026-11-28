// Spike #7: alphaSynth (SoundFont playback of the score) rendered into our own ASIO stream, next to a sample-accurate click.
// Usage: AlphaSynthAsio [--driver "ASIO4ALL v2"] [--buffer 128] [--seconds 12] [--audible]
using System.Diagnostics;
using AlphaTab;
using AlphaTab.Core.EcmaScript;
using AlphaTab.Importer;
using AlphaTab.Midi;
using AlphaTab.Synth;
using NAudio.Wave;

string? Value(string key) => Array.IndexOf(args, key) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
var driver = Value("--driver") ?? "ASIO4ALL v2";
var buffer = int.Parse(Value("--buffer") ?? "128");
var seconds = int.Parse(Value("--seconds") ?? "12");
var audible = args.Contains("--audible");

var sta = new Thread(() => Run(driver, buffer, seconds, audible));
sta.SetApartmentState(ApartmentState.STA);
sta.Start();
sta.Join();

static void Run(string driver, int buffer, int seconds, bool audible)
{
    const double bpm = 80;
    var dir = AppContext.BaseDirectory;
    var settings = new Settings();
    var score = ScoreLoader.LoadAlphaTex(File.ReadAllText(Path.Combine(dir, "groove.atex")), settings);

    using var device = AsioDevice.Open(driver);
    var sampleRate = (int)device.Capabilities.SampleRate;
    var output = new AsioSynthOutput(sampleRate);
    var mixer = new Mixer(output, sampleRate, bpm, audible);
    device.InitPlayback(new AsioPlaybackOptions { Source = mixer.ToWaveProvider(), OutputChannels = [0, 1], BufferSize = buffer });
    Console.WriteLine($"{driver}: {device.CurrentSampleRate} Hz, {device.FramesPerBuffer} frames, out latency {device.OutputLatencySamples} samples{(audible ? ", AUDIBLE" : ", silent")}");

    var synth = new AlphaSynth(output, 500);
    var ready = new ManualResetEventSlim();
    synth.ReadyForPlayback.On(() => ready.Set());
    synth.SoundFontLoadFailed.On(e => Console.WriteLine($"soundfont failed: {e.Message}"));
    synth.MidiLoadFailed.On(e => Console.WriteLine($"midi failed: {e.Message}"));

    var sw = Stopwatch.StartNew();
    synth.LoadSoundFont(new Uint8Array(File.ReadAllBytes(Path.Combine(dir, "sonivox.sf2"))), false);
    Console.WriteLine($"soundfont loaded: {sw.ElapsedMilliseconds} ms");
    sw.Restart();
    var midi = new MidiFile();
    new MidiFileGenerator(score, settings, new AlphaSynthMidiFileHandler(midi, true)).Generate();
    synth.LoadMidiFile(midi);
    Console.WriteLine($"midi generated + loaded: {sw.ElapsedMilliseconds} ms, ready for playback: {ready.Wait(5000)}");
    synth.IsLooping = true;

    // Start device and synth together: sample 0 of the stream = tick 0 of the score.
    output.StartFeeder();
    synth.Play();
    output.WaitUntilBuffered(TimeSpan.FromSeconds(2));
    device.Start();

    var positions = new List<(long Frames, double SynthMs)>();
    var end = Stopwatch.StartNew();
    while (end.Elapsed < TimeSpan.FromSeconds(seconds))
    {
        Thread.Sleep(250);
        positions.Add((output.FramesPlayed, synth.TimePosition));
    }
    device.Stop();
    synth.Stop();
    output.StopFeeder();

    output.Report();
    var deltas = positions.Skip(2).Select(p => p.SynthMs - p.Frames * 1000.0 / sampleRate).ToList();
    Console.WriteLine($"synth TimePosition − audio clock: mean {deltas.Average():0.0} ms, range {deltas.Min():0.0} … {deltas.Max():0.0} ms (synth position is updated per rendered chunk)");
    mixer.VerifyAlignment(bpm);
}

/// <summary>
/// ISynthOutput backed by a ring buffer. A feeder thread asks the synth for samples; the ASIO callback only copies.
/// SamplesPlayed is reported from the feeder thread so the synth is never touched by two threads.
/// </summary>
internal sealed class AsioSynthOutput(int sampleRate) : ISynthOutput
{
    private readonly float[] _ring = new float[sampleRate * 2 * 2]; // 2 s stereo
    private readonly object _lock = new();
    private int _read, _count;
    private long _framesPlayed, _framesReported;
    private volatile bool _playing, _running;
    private Thread? _feeder;
    private readonly List<double> _renderMs = [];

    public double SampleRate => sampleRate;
    public IEventEmitter Ready { get; } = new Emitter();
    public IEventEmitterOfT<double> SamplesPlayed { get; } = new Emitter<double>();
    public IEventEmitter SampleRequest { get; } = new Emitter();
    public long FramesPlayed => Interlocked.Read(ref _framesPlayed);

    public void Open(double bufferTimeInMilliseconds) => ((Emitter)Ready).Trigger();
    public void Activate() { }
    public void Play() => _playing = true;
    public void Pause() => _playing = false;
    public void Destroy() => StopFeeder();
    public Task<IList<ISynthOutputDevice>> EnumerateOutputDevices() => Task.FromResult<IList<ISynthOutputDevice>>([]);
    public Task SetOutputDevice(ISynthOutputDevice device) => Task.CompletedTask;
    public Task<ISynthOutputDevice> GetOutputDevice() => Task.FromResult<ISynthOutputDevice>(null!);

    public void ResetSamples()
    {
        lock (_lock) _read = _count = 0;
    }

    public void AddSamples(Float32Array samples)
    {
        lock (_lock)
        {
            var write = (_read + _count) % _ring.Length;
            foreach (var s in samples)
            {
                if (_count == _ring.Length) break;
                _ring[write] = s;
                write = (write + 1) % _ring.Length;
                _count++;
            }
        }
    }

    /// <summary>Called on the ASIO thread.</summary>
    public void ReadInto(Span<float> buffer)
    {
        if (!_playing)
        {
            buffer.Clear();
            return;
        }
        lock (_lock)
        {
            var n = Math.Min(buffer.Length, _count);
            for (var i = 0; i < n; i++)
            {
                buffer[i] = _ring[_read];
                _read = (_read + 1) % _ring.Length;
            }
            _count -= n;
            buffer[n..].Clear(); // underrun → silence
            if (n < buffer.Length) Interlocked.Increment(ref Underruns);
        }
        Interlocked.Add(ref _framesPlayed, buffer.Length / 2);
    }

    public int Underruns;

    public void StartFeeder()
    {
        _running = true;
        _feeder = new Thread(Feed) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "synth-feeder" };
        _feeder.Start();
    }

    public void StopFeeder()
    {
        _running = false;
        _feeder?.Join();
    }

    public void WaitUntilBuffered(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            lock (_lock) if (_count >= _ring.Length / 4) return;
            Thread.Sleep(1);
        }
    }

    private void Feed()
    {
        while (_running)
        {
            var played = FramesPlayed;
            if (played > _framesReported)
            {
                ((Emitter<double>)SamplesPlayed).Trigger(played - _framesReported);
                _framesReported = played;
            }
            int count;
            lock (_lock) count = _count;
            if (count < _ring.Length / 2)
            {
                var t = Stopwatch.GetTimestamp();
                ((Emitter)SampleRequest).Trigger();
                int after;
                lock (_lock) after = _count;
                if (after > count) _renderMs.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                else Thread.Sleep(1); // synth is at its own look-ahead limit
            }
            else Thread.Sleep(1);
        }
    }

    public void Report()
    {
        var r = _renderMs.Skip(5).ToList();
        Console.WriteLine($"synth render calls {r.Count}: mean {r.DefaultIfEmpty().Average():0.000} ms, max {r.DefaultIfEmpty().Max():0.000} ms; ASIO underruns: {Underruns}");
    }
}

/// <summary>Mixes the synth with a sample-accurate click and captures both separately for offline verification.</summary>
internal sealed class Mixer(AsioSynthOutput synth, int sampleRate, double bpm, bool audible) : ISampleProvider
{
    private readonly List<float> _synthCapture = new(sampleRate * 10);
    private readonly List<float> _clickCapture = new(sampleRate * 10);
    private readonly double _samplesPerBeat = sampleRate * 60.0 / bpm;
    private float[] _tmp = [];
    private long _frame;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);

    public int Read(Span<float> buffer)
    {
        if (_tmp.Length < buffer.Length) _tmp = new float[buffer.Length];
        var synthSpan = _tmp.AsSpan(0, buffer.Length);
        synth.ReadInto(synthSpan);
        for (var i = 0; i < buffer.Length / 2; i++, _frame++)
        {
            var sinceBeat = _frame - (long)Math.Round(Math.Floor(_frame / _samplesPerBeat) * _samplesPerBeat);
            var click = sinceBeat < 300 ? (float)(0.3 * (1 - sinceBeat / 300.0) * Math.Sin(2 * Math.PI * 1000 * sinceBeat / sampleRate)) : 0f;
            var s = synthSpan[2 * i];
            if (_synthCapture.Count < sampleRate * 10)
            {
                _synthCapture.Add(s);
                _clickCapture.Add(click);
            }
            buffer[2 * i] = audible ? s + click : 0f;
            buffer[2 * i + 1] = audible ? synthSpan[2 * i + 1] + click : 0f;
        }
        return buffer.Length;
    }

    /// <summary>Detects synth note onsets (energy rise) and compares them with the 8th-note grid of the groove.</summary>
    public void VerifyAlignment(double bpm)
    {
        using (var w = new WaveFileWriter(Path.Combine(AppContext.BaseDirectory, "synth-capture.wav"), WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2)))
            for (var i = 0; i < _synthCapture.Count; i++) w.WriteSamples([_synthCapture[i], _clickCapture[i]], 0, 2);

        const int window = 32;
        var energy = new List<double>();
        for (var i = 0; i + window <= _synthCapture.Count; i += window)
        {
            double e = 0;
            for (var j = 0; j < window; j++) e += _synthCapture[i + j] * _synthCapture[i + j];
            energy.Add(e);
        }
        var threshold = energy.Max() * 0.02;
        var onsets = new List<double>();
        for (var k = 1; k < energy.Count; k++)
            if (energy[k] > threshold && energy[k] > energy[k - 1] * 4 && (onsets.Count == 0 || k * window - onsets[^1] > sampleRate * 0.1))
                onsets.Add(k * window);

        var sixteenth = sampleRate * 60.0 / bpm / 4;
        var errors = onsets.Select(o => (o - Math.Round(o / sixteenth) * sixteenth) * 1000.0 / sampleRate).ToList();
        var mean = errors.DefaultIfEmpty().Average();
        var sd = Math.Sqrt(errors.Select(e => (e - mean) * (e - mean)).DefaultIfEmpty().Average());
        Console.WriteLine($"synth onsets in first {_synthCapture.Count / sampleRate} s: {onsets.Count}; offset to 16th grid (click grid subdivided): mean {mean:0.00} ms, SD {sd:0.00} ms, max |error| {errors.Select(Math.Abs).DefaultIfEmpty().Max():0.00} ms (detection resolution {window * 1000.0 / sampleRate:0.0} ms)");
    }
}

internal sealed class Emitter : IEventEmitter
{
    private readonly List<Action> _handlers = [];
    public Action On(Action value) { _handlers.Add(value); return () => Off(value); }
    public void Off(Action value) => _handlers.Remove(value);
    public void Trigger() { foreach (var h in _handlers.ToArray()) h(); }
}

internal sealed class Emitter<T> : IEventEmitterOfT<T>
{
    private readonly List<Action<T>> _handlers = [];
    private readonly List<Action> _plain = [];
    public Action On(Action<T> value) { _handlers.Add(value); return () => Off(value); }
    public void Off(Action<T> value) => _handlers.Remove(value);
    public Action On(Action value) { _plain.Add(value); return () => Off(value); }
    public void Off(Action value) => _plain.Remove(value);
    public void Trigger(T arg)
    {
        foreach (var h in _handlers.ToArray()) h(arg);
        foreach (var h in _plain.ToArray()) h();
    }
}
