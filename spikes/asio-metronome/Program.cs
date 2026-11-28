// Spike #5: ASIO output with a sample-accurate metronome; measures callback regularity and audio-clock drift.
// Usage: AsioMetronome [--list] [--driver "<name>"] [--seconds 10] [--bpm 120] [--buffer <frames>] [--audible]
// Without --audible the device plays silence (timing is measured the same way).
using System.Diagnostics;
using NAudio.Wave;

var opts = Args.Parse(args);
var drivers = AsioDevice.GetDriverNames();
Console.WriteLine("ASIO drivers: " + string.Join(" | ", drivers));
if (opts.List) return;

// ASIO drivers are COM objects and must be created on an STA thread.
var sta = new Thread(() =>
{
    foreach (var name in opts.Driver is null ? drivers : [opts.Driver])
        RunDriver(name, opts);
});
sta.SetApartmentState(ApartmentState.STA);
sta.Start();
sta.Join();

static void RunDriver(string name, Args opts)
{
    Console.WriteLine();
    Console.WriteLine($"=== {name}");
    AsioDevice device;
    try
    {
        device = AsioDevice.Open(name);
    }
    catch (Exception e)
    {
        Console.WriteLine($"  open failed: {e.GetType().Name}: {e.Message}");
        return;
    }

    using (device)
    {
        var cap = device.Capabilities;
        Console.WriteLine($"  channels in/out {cap.NbInputChannels}/{cap.NbOutputChannels}, sample rate {cap.SampleRate}, " +
                          $"buffer min/pref/max {cap.BufferMinSize}/{cap.BufferPreferredSize}/{cap.BufferMaxSize} (granularity {cap.BufferGranularity})");
        if (cap.NbOutputChannels == 0)
        {
            Console.WriteLine("  no output channels (device not connected?)");
            return;
        }

        var sampleRate = (int)cap.SampleRate;
        var metronome = new MetronomeProvider(sampleRate, opts.Bpm, opts.Audible);
        try
        {
            device.InitPlayback(new AsioPlaybackOptions
            {
                Source = metronome.ToWaveProvider(),
                OutputChannels = [0, Math.Min(1, cap.NbOutputChannels - 1)],
                BufferSize = opts.Buffer,
            });
        }
        catch (Exception e)
        {
            Console.WriteLine($"  init failed: {e.GetType().Name}: {e.Message}");
            return;
        }

        Console.WriteLine($"  running at {device.CurrentSampleRate} Hz, {device.FramesPerBuffer} frames/buffer " +
                          $"({1000.0 * device.FramesPerBuffer / device.CurrentSampleRate:0.00} ms), " +
                          $"reported latency in/out {device.InputLatencySamples}/{device.OutputLatencySamples} samples " +
                          $"({1000.0 * device.InputLatencySamples / device.CurrentSampleRate:0.0}/{1000.0 * device.OutputLatencySamples / device.CurrentSampleRate:0.0} ms)" +
                          (opts.Audible ? ", AUDIBLE" : ", silent"));
        device.Start();
        Thread.Sleep(TimeSpan.FromSeconds(opts.Seconds));
        device.Stop();

        metronome.Report(device.FramesPerBuffer);
        var wav = Path.Combine(AppContext.BaseDirectory, $"metronome-{Sanitize(name)}.wav");
        metronome.WriteWav(wav, seconds: 4);
        Console.WriteLine($"  first 4 s of the generated stream: {wav}");
        MetronomeProvider.VerifyClickPositions(wav, sampleRate, opts.Bpm);
    }
}

static string Sanitize(string s) => string.Concat(s.Where(char.IsLetterOrDigit));

/// <summary>
/// Generates clicks at exact sample positions (sample index = beat * samplesPerBeat) and records a QPC timestamp
/// for every Read call, which the ASIO driver triggers once per buffer switch.
/// </summary>
internal sealed class MetronomeProvider(int sampleRate, double bpm, bool audible) : ISampleProvider
{
    private const int ClickLengthSamples = 480;
    private readonly double _samplesPerBeat = sampleRate * 60.0 / bpm;
    private readonly List<(long Qpc, long SamplePosition)> _callbacks = new(capacity: 20000);
    private readonly List<float> _capture = new(capacity: sampleRate * 4);
    private long _position; // frames written so far

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);

    public int Read(Span<float> buffer)
    {
        _callbacks.Add((Stopwatch.GetTimestamp(), _position));
        const int offset = 0;
        var count = buffer.Length;
        var frames = count / 2;
        for (var i = 0; i < frames; i++)
        {
            var frame = _position + i;
            var beat = (long)Math.Floor(frame / _samplesPerBeat);
            var sinceBeat = frame - (long)Math.Round(beat * _samplesPerBeat);
            var value = 0f;
            if (sinceBeat is >= 0 and < ClickLengthSamples)
            {
                var freq = beat % 4 == 0 ? 1500.0 : 1000.0; // accent on beat 1
                var envelope = 1.0 - (double)sinceBeat / ClickLengthSamples;
                value = (float)(0.5 * envelope * Math.Sin(2 * Math.PI * freq * sinceBeat / sampleRate));
            }
            if (_capture.Count < sampleRate * 4) _capture.Add(value);
            buffer[offset + 2 * i] = audible ? value : 0f;
            buffer[offset + 2 * i + 1] = audible ? value : 0f;
        }
        _position += frames;
        return count;
    }

    public void Report(int framesPerBuffer)
    {
        var cb = _callbacks.Skip(20).ToList(); // skip start-up
        if (cb.Count < 10)
        {
            Console.WriteLine($"  only {_callbacks.Count} callbacks received");
            return;
        }
        var expectedMs = 1000.0 * framesPerBuffer / sampleRate;
        var intervals = cb.Zip(cb.Skip(1), (a, b) => (b.Qpc - a.Qpc) * 1000.0 / Stopwatch.Frequency).ToList();
        var mean = intervals.Average();
        var sd = Math.Sqrt(intervals.Sum(x => (x - mean) * (x - mean)) / intervals.Count);
        var sorted = intervals.OrderBy(x => x).ToList();
        var late = intervals.Count(x => x > expectedMs * 1.5);
        Console.WriteLine($"  callbacks {cb.Count}: interval mean {mean:0.000} ms (expected {expectedMs:0.000}), SD {sd:0.000} ms, " +
                          $"min {sorted[0]:0.000}, p99 {sorted[(int)(sorted.Count * 0.99)]:0.000}, max {sorted[^1]:0.000} ms, >1.5x late: {late}");

        // Linear fit sample position -> QPC time: residuals = how well QPC maps onto the audio clock; slope = drift.
        var xs = cb.Select(c => (double)c.SamplePosition).ToArray();
        var ys = cb.Select(c => c.Qpc * 1000.0 / Stopwatch.Frequency).ToArray();
        var mx = xs.Average();
        var my = ys.Average();
        var slope = xs.Zip(ys, (x, y) => (x - mx) * (y - my)).Sum() / xs.Sum(x => (x - mx) * (x - mx));
        var residuals = xs.Zip(ys, (x, y) => y - (my + slope * (x - mx))).ToArray();
        var rsd = Math.Sqrt(residuals.Sum(r => r * r) / residuals.Length);
        var nominal = 1000.0 / sampleRate;
        Console.WriteLine($"  audio clock vs QPC: drift {(slope / nominal - 1) * 1e6:0.0} ppm, mapping residual SD {rsd:0.000} ms, max |residual| {residuals.Max(Math.Abs):0.000} ms");
    }

    public void WriteWav(string path, int seconds)
    {
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1));
        writer.WriteSamples(_capture.Take(sampleRate * seconds).ToArray(), 0, Math.Min(_capture.Count, sampleRate * seconds));
    }

    /// <summary>Re-reads the WAV and finds click onsets; compares them with the ideal beat positions.</summary>
    public static void VerifyClickPositions(string path, int sampleRate, double bpm)
    {
        using var reader = new WaveFileReader(path);
        var samples = new float[reader.Length / 4];
        var read = reader.ToSampleProvider().Read(samples);
        var onsets = new List<int>();
        for (var i = 1; i < read; i++)
            if (samples[i] != 0 && samples[i - 1] == 0 && (onsets.Count == 0 || i - onsets[^1] > sampleRate / 20))
                onsets.Add(i - 1); // sine starts at 0 on the onset sample
        var spb = sampleRate * 60.0 / bpm;
        var errors = onsets.Select((o, k) => o - Math.Round(k * spb)).ToList();
        Console.WriteLine($"  click onsets found: {onsets.Count}, max deviation from ideal beat position: {errors.Select(Math.Abs).DefaultIfEmpty().Max()} samples");
    }
}

internal sealed record Args(bool List, string? Driver, int Seconds, double Bpm, int? Buffer, bool Audible)
{
    public static Args Parse(string[] a)
    {
        string? Value(string key) => Array.IndexOf(a, key) is var i and >= 0 && i + 1 < a.Length ? a[i + 1] : null;
        return new Args(a.Contains("--list"), Value("--driver"), int.Parse(Value("--seconds") ?? "10"),
            double.Parse(Value("--bpm") ?? "120"), Value("--buffer") is { } b ? int.Parse(b) : null, a.Contains("--audible"));
    }
}
