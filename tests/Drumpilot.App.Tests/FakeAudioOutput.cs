using Drumpilot.Audio;

namespace Drumpilot.App.Tests;

/// <summary>Drivers without hardware: each name maps to what it offers, or to the error it raises when opened.</summary>
internal sealed class FakeAudioOutput : IAudioOutput
{
    public Dictionary<string, AsioDriverInfo> Drivers { get; } = [];
    public HashSet<string> Unplugged { get; } = [];
    public List<string> Probed { get; } = [];
    public List<AudioOutputSettings> Checked { get; } = [];
    public List<AudioOutputSettings> Tones { get; } = [];

    public static AsioDriverInfo Umc { get; } = new("UMC ASIO Driver", 4, 192000, [44100, 48000, 96000, 192000], [32, 64, 128, 256, 512], 128);

    public IReadOnlyList<string> GetDriverNames() => Drivers.Keys.Concat(Unplugged).ToList();

    public Task<AsioDriverInfo> ProbeAsync(string driver)
    {
        Probed.Add(driver);
        return Unplugged.Contains(driver)
            ? Task.FromException<AsioDriverInfo>(new AudioOutputException(AudioOutputError.OpenFailed, driver, "No device is connected."))
            : Task.FromResult(Drivers[driver]);
    }

    public Task<AudioOutputStatus> CheckAsync(AudioOutputSettings settings)
    {
        Checked.Add(settings);
        return Task.FromResult(Status(settings));
    }

    public Task<AudioOutputStatus> PlayTestToneAsync(AudioOutputSettings settings)
    {
        Tones.Add(settings);
        return Task.FromResult(Status(settings));
    }

    public AudioEngine? Engine { get; private set; }

    /// <summary>Output latency the fake driver reports (#28).</summary>
    public int LatencySamples { get; set; }

    public AudioOutputStatus? EngineStatus => Engine is { } e ? new AudioOutputStatus(e.SampleRate, 128, LatencySamples) : null;

    public event EventHandler? EngineStopped;

    public List<AudioOutputSettings> Started { get; } = [];

    /// <summary>What starting the engine waits for (#234: a slow ASIO driver).</summary>
    public Task Starting { get; set; } = Task.CompletedTask;

    /// <summary>Starting the engine fails with this.</summary>
    public AudioOutputException? StartFailure { get; set; }

    public async Task<AudioEngine> StartEngineAsync(AudioOutputSettings settings)
    {
        Started.Add(settings);
        await Starting;
        if (StartFailure is { } failure)
            throw failure;
        return Engine ??= new AudioEngine(settings.SampleRate > 0 ? settings.SampleRate : 48000);
    }

    public Task StopEngineAsync()
    {
        if (Engine is not null)
        {
            Engine = null;
            EngineStopped?.Invoke(this, EventArgs.Empty);
        }
        return Task.CompletedTask;
    }

    // Reported latency: one buffer plus 1 ms of converter.
    private static AudioOutputStatus Status(AudioOutputSettings s) => new(s.SampleRate, s.BufferSize, s.BufferSize + s.SampleRate / 1000);

    public void Dispose()
    {
    }
}
