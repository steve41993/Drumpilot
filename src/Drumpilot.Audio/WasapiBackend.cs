using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Drumpilot.Audio;

/// <summary>
/// Windows audio (WASAPI, shared mode) as an output next to ASIO (#107): the Windows default device or any active output
/// device, so nothing needs to be set up (e.g. to just write an exercise down). Latency is higher than with ASIO
/// (≈ 10–40 ms); setting it up for judging is up to the user (#28 compensates the reported latency).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WasapiBackend
{
    public static bool IsWasapi(string driver) => driver.StartsWith(AudioOutputSettings.WasapiPrefix, StringComparison.Ordinal);

    // WASAPI is COM as well but wants a multithreaded apartment: its calls run on the thread pool, the ASIO thread waits.
    private static T Mta<T>(Func<T> work) => Task.Run(work).GetAwaiter().GetResult();

    public static IReadOnlyList<string> DeviceNames() => Mta(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        return (IReadOnlyList<string>)
        [
            AudioOutputSettings.WindowsDefault,
            .. enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(d => AudioOutputSettings.WasapiPrefix + d.FriendlyName),
        ];
    });

    /// <summary>A shared-mode device runs at its mix format's rate: one rate, buffers of 5–40 ms.</summary>
    public static AsioDriverInfo Probe(string driver) => Mta(() =>
    {
        using var enumerator = new MMDeviceEnumerator();
        var rate = MixRate(Find(enumerator, driver));
        return new AsioDriverInfo(driver, 2, rate, [rate], [rate / 200, rate / 100, rate / 50, rate / 25], rate / 100);
    });

    public static AudioOutputStatus Check(AudioOutputSettings settings) => Mta(() =>
    {
        var (player, _, status) = Prepare(settings, (rate, channels) => new TestTone(rate, channels, amplitude: 0));
        player.Dispose();
        return status;
    });

    public static AudioOutputStatus PlayTestTone(AudioOutputSettings settings) => Mta(() =>
    {
        var (player, source, status) = Prepare(settings, (rate, channels) => new TestTone(rate, channels));
        using (player)
        {
            player.Play();
            Thread.Sleep(((TestTone)source).Duration + TimeSpan.FromMilliseconds(150));
            player.Stop();
        }
        return status;
    });

    /// <summary>Starts the engine on the device; <paramref name="stopped"/> runs when Windows ends the stream (device removed, …).</summary>
    public static (WasapiPlayer Player, AudioEngine Engine, AudioOutputStatus Status) Start(AudioOutputSettings settings, Action stopped) => Mta(() =>
    {
        var (player, source, status) = Prepare(settings, (rate, channels) => new AudioEngine(rate, channels));
        var engine = (AudioEngine)source;
        engine.Prepare(2 * status.BufferSize);
        player.PlaybackStopped += (_, _) => stopped();
        player.Play();
        return (player, engine, status);
    });

    public static void Dispose(WasapiPlayer player) => Mta(() =>
    {
        player.Dispose();
        return true;
    });

    private static (WasapiPlayer Player, ISampleProvider Source, AudioOutputStatus Status) Prepare(AudioOutputSettings settings,
        Func<int, int, ISampleProvider> createSource)
    {
        var driver = settings.Driver!;
        using var enumerator = new MMDeviceEnumerator();
        var device = Find(enumerator, driver);
        var rate = MixRate(device);
        // The buffer setting (frames) becomes the stream latency; shared mode needs at least ≈ 10 ms (less with IAudioClient3).
        var latencyMs = Math.Max(10, (int)Math.Round(1000.0 * settings.BufferSize / rate));
        var builder = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(latencyMs);
        // "Windows default" follows the default device when it changes or is unplugged; a chosen device may use IAudioClient3
        // low latency instead (NAudio cannot combine the two).
        builder = driver == AudioOutputSettings.WindowsDefault
            ? builder.WithDefaultDeviceStreamRouting()
            : builder.WithDevice(device).WithLowLatency(true);
        var source = createSource(rate, 2);
        WasapiPlayer? player = null;
        try
        {
            // Stream routing is set up asynchronously; this runs on the thread pool, so waiting is safe.
            player = builder.BuildAsync().GetAwaiter().GetResult();
            player.Init(source.ToWaveProvider());
        }
        catch (Exception e)
        {
            player?.Dispose();
            throw new AudioOutputException(AudioOutputError.InitFailed, driver, e.Message, e);
        }
        var frames = rate * Math.Max(1, player.LatencyMilliseconds) / 1000;
        return (player, source, new AudioOutputStatus(rate, rate * latencyMs / 1000, frames));
    }

    private static int MixRate(MMDevice device)
    {
        using var client = device.CreateAudioClient();
        return client.MixFormat.SampleRate;
    }

    private static MMDevice Find(MMDeviceEnumerator enumerator, string driver)
    {
        try
        {
            if (driver == AudioOutputSettings.WindowsDefault)
                return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                       .FirstOrDefault(d => AudioOutputSettings.WasapiPrefix + d.FriendlyName == driver)
                   ?? throw new AudioOutputException(AudioOutputError.OpenFailed, driver, "The device is not available.");
        }
        catch (Exception e) when (e is not AudioOutputException)
        {
            throw new AudioOutputException(AudioOutputError.OpenFailed, driver, e.Message, e);
        }
    }
}
