using Drumpilot.App.Services;

namespace Drumpilot.App.Tests;

/// <summary>#198: the engine ended (a driver reset, the Audio tab opened the driver): it starts again for the kit.</summary>
[Collection(nameof(KitRestartTests))] // timing: a restart that ends within 3 s counts as quick, so not beside the parallel tests
public sealed class KitRestartTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly FakeAudioOutput _output = new();

    public KitRestartTests() => _store = new SettingsStore(Path.Combine(_dir, "settings.json"));

    public void Dispose() => TempDirectory.Delete(_dir);

    private AudioService Kit(bool enabled)
    {
        // The SoundFont's sounds: lighter than decoding the built-in sample kit for every test.
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = enabled, KitPath = Audio.DrumPlaybackSettings.SoundFontSounds } });
        return new AudioService(_output, _store);
    }

    [Fact]
    public async Task With_the_kit_on_the_engine_starts_again_with_the_saved_output()
    {
        var audio = Kit(enabled: true);
        await audio.StartKitAsync();
        _output.Engine.ShouldNotBeNull();
        _store.Save(_store.Load() with { Audio = new Audio.AudioOutputSettings { Driver = "UMC ASIO Driver", SampleRate = 96000, BufferSize = 64 } });

        await _output.StopEngineAsync(); // the driver asked for a reset after a change in its control panel
        // The kit's channel is on the new engine (the fake reports the engine a moment before the restart attaches the channels).
        await Eventually.True(() => _output.Engine?.Mixer.Channels.Any(c => c.Name == "Kit") == true, "The engine did not start again for the kit.");
        audio.KitRestarts.ShouldBe(1);
        _output.Started[^1].SampleRate.ShouldBe(96000); // with what is saved now
    }

    [Fact]
    public async Task With_the_kit_off_the_engine_waits_for_the_next_play()
    {
        var audio = Kit(enabled: false);
        (await audio.EnsureEngineAsync()).ShouldNotBeNull();

        await _output.StopEngineAsync();
        await Task.Delay(AudioService.RestartDelay * 3, TestContext.Current.CancellationToken);
        _output.Engine.ShouldBeNull();
        audio.KitRestarts.ShouldBe(0);
    }

    [Fact]
    public async Task A_driver_that_keeps_ending_right_after_the_start_is_given_up()
    {
        var audio = Kit(enabled: true);
        await audio.StartKitAsync();
        for (var stop = 1; stop <= AudioService.MaxQuickRestarts + 1; stop++)
        {
            await Eventually.True(() => _output.Engine is not null, $"The engine did not start again before stop {stop}.");
            await _output.StopEngineAsync();
        }
        await Task.Delay(AudioService.RestartDelay * 3, TestContext.Current.CancellationToken);
        _output.Engine.ShouldBeNull(); // the next play starts it again
        audio.KitRestarts.ShouldBe(AudioService.MaxQuickRestarts);
    }

    [Fact]
    public async Task Nothing_starts_again_once_closed()
    {
        var audio = Kit(enabled: true);
        await audio.StartKitAsync();
        audio.Dispose(); // Drumpilot exits: the output stops last
        await _output.StopEngineAsync();
        await Task.Delay(AudioService.RestartDelay * 3, TestContext.Current.CancellationToken);
        _output.Engine.ShouldBeNull();
    }
}

[CollectionDefinition(nameof(KitRestartTests), DisableParallelization = true)]
public sealed class KitRestartTestGroup;
