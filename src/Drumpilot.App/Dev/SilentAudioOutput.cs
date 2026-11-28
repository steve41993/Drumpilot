#if DEBUG
using System.Diagnostics;
using Drumpilot.Audio;

namespace Drumpilot.App.Dev;

/// <summary>
/// A silent output device for the dev tools (#91, Debug builds with DRUMPILOT_SILENT_AUDIO=1): a thread pulls the audio engine
/// in real time and drops the samples, so the engine's clock, the transport, the cursor and judging run as with a device, but
/// nothing is heard and no audio hardware is needed. Hits from <c>simulate_hits</c> are stamped from this clock, so their
/// judgements are exact.
/// </summary>
internal sealed class SilentAudioOutput : IAudioOutput
{
    public const string DriverName = "Silent (dev)";
    private const int SampleRate = 48000;
    private const int BufferSize = 256;
    private const int LatencySamples = BufferSize + SampleRate / 1000; // one buffer plus 1 ms, like a real driver reports

    private static readonly AsioDriverInfo Info = new(DriverName, 2, SampleRate, [SampleRate], [BufferSize], BufferSize);

    private Thread? _thread;
    private volatile bool _running;

    public AudioEngine? Engine { get; private set; }

    public AudioOutputStatus? EngineStatus => Engine is null ? null : Status;

    private static AudioOutputStatus Status { get; } = new(SampleRate, BufferSize, LatencySamples);

    public event EventHandler? EngineStopped;

    public IReadOnlyList<string> GetDriverNames() => [DriverName];

    public Task<AsioDriverInfo> ProbeAsync(string driver) => Task.FromResult(Info);

    public Task<AudioOutputStatus> CheckAsync(AudioOutputSettings settings) => Task.FromResult(Status);

    public Task<AudioOutputStatus> PlayTestToneAsync(AudioOutputSettings settings) => Task.FromResult(Status);

    public Task<AudioEngine> StartEngineAsync(AudioOutputSettings settings)
    {
        if (Engine is { } running)
            return Task.FromResult(running);
        var engine = new AudioEngine(SampleRate);
        engine.Prepare(BufferSize);
        Engine = engine;
        _running = true;
        _thread = new Thread(() => Run(engine)) { IsBackground = true, Name = "Silent audio (dev)", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        return Task.FromResult(engine);
    }

    // Renders as many buffers as real time demands, like a device pulling them.
    private void Run(AudioEngine engine)
    {
        var buffer = new float[2 * BufferSize];
        var clock = Stopwatch.StartNew();
        long frames = 0;
        while (_running)
        {
            while (frames < clock.Elapsed.TotalSeconds * SampleRate)
            {
                engine.Read(buffer);
                frames += BufferSize;
            }
            Thread.Sleep(1);
        }
    }

    public Task StopEngineAsync()
    {
        if (Engine is null)
            return Task.CompletedTask;
        _running = false;
        _thread?.Join();
        Engine = null;
        EngineStopped?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _running = false;
        _thread?.Join();
    }
}
#endif
