using System.Collections.Concurrent;
using System.Runtime.Versioning;
using NAudio.Wave;

namespace Drumpilot.Audio;

/// <summary>
/// Audio output via NAudio: ASIO drivers (#18, spike #5) and Windows audio devices (WASAPI, #107). ASIO drivers are COM
/// objects, so every call runs on one STA thread that this class owns (WASAPI calls are passed on to a multithreaded
/// apartment from there); callers await the result. It also hosts the running <see cref="AudioEngine"/> (#19): an output
/// is opened once at a time, so probing, checking or the test tone stop the engine first.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AudioOutput : IAudioOutput
{
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;
    private IDisposable? _engineDevice; // AsioDevice or WasapiOut; ASIO thread only
    private AudioEngine? _engine;

    public AudioOutput()
    {
        _thread = new Thread(() =>
        {
            foreach (var work in _work.GetConsumingEnumerable())
                work();
        }) { IsBackground = true, Name = "ASIO" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public event EventHandler? EngineStopped;

    public AudioEngine? Engine => Volatile.Read(ref _engine);

    public AudioOutputStatus? EngineStatus { get; private set; }

    /// <summary>Windows outputs first (the default one needs no setup), then the ASIO drivers.</summary>
    public IReadOnlyList<string> GetDriverNames() => [.. WasapiBackend.DeviceNames(), .. AsioDevice.GetDriverNames()];

    public Task<AsioDriverInfo> ProbeAsync(string driver) => Run(() =>
    {
        StopEngine();
        if (WasapiBackend.IsWasapi(driver))
            return WasapiBackend.Probe(driver);
        using var device = Open(driver);
        var cap = device.Capabilities;
        if (cap.NbOutputChannels == 0)
            throw new AudioOutputException(AudioOutputError.NoOutputs, driver);
        var current = (int)cap.SampleRate;
        var rates = AsioDriverInfo.CandidateSampleRates.Where(device.IsSampleRateSupported).Append(current).Distinct().Order().ToList();
        return new AsioDriverInfo(driver, cap.NbOutputChannels, current, rates,
            AsioDriverInfo.BufferSizesFor(cap.BufferMinSize, cap.BufferMaxSize, cap.BufferPreferredSize, cap.BufferGranularity),
            cap.BufferPreferredSize);
    });

    public Task<AudioOutputStatus> CheckAsync(AudioOutputSettings settings) => Run(() =>
    {
        StopEngine();
        if (WasapiBackend.IsWasapi(settings.Driver!))
            return WasapiBackend.Check(settings);
        using var device = Open(settings.Driver!);
        Init(device, settings, (rate, channels) => new TestTone(rate, channels, amplitude: 0));
        return Status(device);
    });

    public Task<AudioOutputStatus> PlayTestToneAsync(AudioOutputSettings settings) => Run(() =>
    {
        StopEngine();
        if (WasapiBackend.IsWasapi(settings.Driver!))
            return WasapiBackend.PlayTestTone(settings);
        using var device = Open(settings.Driver!);
        var tone = (TestTone)Init(device, settings, (rate, channels) => new TestTone(rate, channels));
        device.Start();
        // The driver calls back on its own thread; this thread only waits (spike #5 did the same).
        Thread.Sleep(tone.Duration + TimeSpan.FromMilliseconds(100));
        device.Stop();
        return Status(device);
    });

    public Task<AudioEngine> StartEngineAsync(AudioOutputSettings settings) => Run(() =>
    {
        if (_engine is { } running)
            return running;
        if (WasapiBackend.IsWasapi(settings.Driver!))
        {
            var (player, started, status) = WasapiBackend.Start(settings, () => Post(StopEngine));
            _engineDevice = player;
            EngineStatus = status;
            Volatile.Write(ref _engine, started);
            return started;
        }
        var device = Open(settings.Driver!);
        try
        {
            var engine = (AudioEngine)Init(device, settings, (rate, channels) => new AudioEngine(rate, channels));
            engine.Prepare(device.FramesPerBuffer);
            // Driver faults and setting changes (e.g. the rate changed in its control panel) end the engine; the owner restarts it.
            device.Stopped += (_, _) => Post(StopEngine);
            device.DriverResetRequest += (_, _) => Post(StopEngine);
            device.Start();
            _engineDevice = device;
            EngineStatus = Status(device);
            Volatile.Write(ref _engine, engine);
            return engine;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    });

    public Task StopEngineAsync() => Run(() =>
    {
        StopEngine();
        return true;
    });

    private void StopEngine()
    {
        if (_engineDevice is not { } device)
            return;
        _engineDevice = null;
        Volatile.Write(ref _engine, null);
        EngineStatus = null;
        if (device is WasapiPlayer player)
            WasapiBackend.Dispose(player);
        else
            device.Dispose(); // stops it
        EngineStopped?.Invoke(this, EventArgs.Empty);
    }

    private static AsioDevice Open(string driver)
    {
        try
        {
            return AsioDevice.Open(driver);
        }
        catch (Exception e) when (e is not AudioOutputException)
        {
            throw new AudioOutputException(AudioOutputError.OpenFailed, driver, e.Message, e);
        }
    }

    // The source's format sets the driver's sample rate; a rate the driver does not support falls back to its current one.
    private static ISampleProvider Init(AsioDevice device, AudioOutputSettings settings, Func<int, int, ISampleProvider> createSource)
    {
        var outputs = device.Capabilities.NbOutputChannels;
        if (outputs == 0)
            throw new AudioOutputException(AudioOutputError.NoOutputs, device.DriverName);
        var first = Math.Clamp(settings.FirstChannel, 0, outputs - 1);
        int[] channels = first + 1 < outputs ? [first, first + 1] : [first];
        var rate = device.IsSampleRateSupported(settings.SampleRate) ? settings.SampleRate : (int)device.Capabilities.SampleRate;
        var source = createSource(rate, channels.Length);
        try
        {
            device.InitPlayback(AsioPlaybackOptions.From(source, channels, settings.BufferSize));
        }
        catch (Exception e)
        {
            throw new AudioOutputException(AudioOutputError.InitFailed, device.DriverName, e.Message, e);
        }
        return source;
    }

    private static AudioOutputStatus Status(AsioDevice device) =>
        new(device.CurrentSampleRate, device.FramesPerBuffer, device.OutputLatencySamples);

    private void Post(Action work)
    {
        if (!_work.IsAddingCompleted)
            _work.Add(work);
    }

    private Task<T> Run<T>(Func<T> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                result.SetResult(work());
            }
            catch (Exception e)
            {
                result.SetException(e);
            }
        });
        return result.Task;
    }

    public void Dispose()
    {
        Post(StopEngine);
        _work.CompleteAdding();
    }
}
