namespace Drumpilot.Audio;

/// <summary>The chosen ASIO output (#18). Without a driver no output has been chosen yet.</summary>
public sealed record AudioOutputSettings
{
    /// <summary>48 kHz / 128 frames: about 2.7 ms per buffer; 192 kHz brings no benefit (spike #5).</summary>
    public const int DefaultSampleRate = 48000;
    public const int DefaultBufferSize = 128;

    /// <summary>Windows audio outputs (WASAPI, #107) are listed with this prefix next to the ASIO drivers.</summary>
    public const string WasapiPrefix = "WASAPI: ";

    /// <summary>The Windows default output device: used when no output is chosen, so nothing needs setting up.</summary>
    public const string WindowsDefault = WasapiPrefix + "Windows default";

    public string? Driver { get; init; }
    public int SampleRate { get; init; } = DefaultSampleRate;
    public int BufferSize { get; init; } = DefaultBufferSize;

    /// <summary>First output channel (0-based); the stereo pair is this channel and the next one.</summary>
    public int FirstChannel { get; init; }
}

/// <summary>What an ASIO driver offers, read when it is chosen.</summary>
/// <param name="CurrentSampleRate">The rate the driver runs at right now (set in its control panel).</param>
public sealed record AsioDriverInfo(string Name, int OutputChannels, int CurrentSampleRate, IReadOnlyList<int> SampleRates,
    IReadOnlyList<int> BufferSizes, int PreferredBufferSize)
{
    /// <summary>The rates offered for selection, if the driver supports them.</summary>
    public static IReadOnlyList<int> CandidateSampleRates { get; } = [44100, 48000, 88200, 96000, 176400, 192000];

    /// <summary>First channel of every output pair: Out 1/2, Out 3/4, … (a single channel on a mono device).</summary>
    public IReadOnlyList<int> ChannelPairs => Enumerable.Range(0, (OutputChannels + 1) / 2).Select(i => 2 * i).ToList();

    /// <summary>
    /// Buffer sizes worth offering. ASIO reports min, max, preferred and a granularity: -1 means powers of two,
    /// 0 means only the preferred size, otherwise steps of that many frames (shown as the powers of two that fit).
    /// </summary>
    public static IReadOnlyList<int> BufferSizesFor(int min, int max, int preferred, int granularity)
    {
        if (granularity == 0 || min >= max)
            return [preferred];
        var sizes = new SortedSet<int> { preferred };
        for (var size = 1; size <= max; size *= 2)
            if (size >= min && (granularity < 0 || (size - min) % granularity == 0))
                sizes.Add(size);
        return sizes.ToList();
    }
}

/// <summary>What the driver actually runs at with the chosen settings.</summary>
public sealed record AudioOutputStatus(int SampleRate, int BufferSize, int OutputLatencySamples)
{
    /// <summary>Output latency reported by the driver (buffer plus converter), the base for latency compensation (#28).</summary>
    public double OutputLatencyMs => 1000.0 * OutputLatencySamples / SampleRate;
}

public enum AudioOutputError
{
    /// <summary>The driver could not be opened, e.g. the interface is unplugged ("No device is connected").</summary>
    OpenFailed,

    /// <summary>The driver opened but offers no outputs.</summary>
    NoOutputs,

    /// <summary>The driver refused the settings.</summary>
    InitFailed,
}

public sealed class AudioOutputException(AudioOutputError error, string driver, string? detail = null, Exception? inner = null)
    : Exception($"{driver}: {error} {detail}".Trim(), inner)
{
    public AudioOutputError Error { get; } = error;
    public string Driver { get; } = driver;
    public string? Detail { get; } = detail;
}

/// <summary>The audio output device. All calls are asynchronous because ASIO drivers live on their own STA thread.</summary>
public interface IAudioOutput : IDisposable
{
    IReadOnlyList<string> GetDriverNames();

    /// <summary>Opens the driver and reads what it offers.</summary>
    /// <exception cref="AudioOutputException">The driver cannot be opened or has no outputs.</exception>
    Task<AsioDriverInfo> ProbeAsync(string driver);

    /// <summary>Prepares the output with the settings, without playing, and reports what the driver runs at.</summary>
    /// <exception cref="AudioOutputException"/>
    Task<AudioOutputStatus> CheckAsync(AudioOutputSettings settings);

    /// <summary>Plays a short tone on the chosen outputs.</summary>
    /// <exception cref="AudioOutputException"/>
    Task<AudioOutputStatus> PlayTestToneAsync(AudioOutputSettings settings);

    /// <summary>The running engine, or null.</summary>
    AudioEngine? Engine { get; }

    /// <summary>What the running engine's device reports (rate, buffer, output latency), or null.</summary>
    AudioOutputStatus? EngineStatus { get; }

    /// <summary>The engine ended: stopped, a driver fault, the driver's settings changed, or the settings page opened the driver.</summary>
    event EventHandler? EngineStopped;

    /// <summary>Opens the output with the settings and starts the engine (or returns the running one).</summary>
    /// <exception cref="AudioOutputException"/>
    Task<AudioEngine> StartEngineAsync(AudioOutputSettings settings);

    Task StopEngineAsync();
}
