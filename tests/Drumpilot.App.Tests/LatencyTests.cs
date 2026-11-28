using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#28: Settings → Latency.</summary>
public sealed class LatencyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeAudioOutput _output = new() { LatencySamples = 288 }; // 6 ms at 48 kHz
    private readonly FakeMidiInput _input = new() { Ports = { "Alesis 3" } };
    private readonly MemoryDeviceStore _devices = new();
    private readonly SettingsStore _store;
    private readonly AudioService _audio;
    private readonly MidiService _midi;
    private readonly LatencyViewModel _vm;

    public LatencyTests()
    {
        // Expected texts use English number formats; the app itself formats with the Windows culture.
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _store.Save(new AppSettings { Audio = new() { Driver = "Fake", SampleRate = 48000 } });
        _audio = new AudioService(_output, _store);
        _midi = new MidiService(_input, _store, _devices);
        _vm = new LatencyViewModel(_audio, _midi, _store, action => action());
    }

    public void Dispose()
    {
        _audio.Dispose();
        TempDirectory.Delete(_dir);
    }

    private async Task LoadWithInputAsync()
    {
        _store.Save(_store.Load() with { Midi = new() { Port = "Alesis 3" } });
        await _vm.LoadAsync();
    }

    private void Tap(int click, double offsetMs) => _vm.Add(click * 60_000 / 90.0 + offsetMs);

    [Fact]
    public async Task Without_a_midi_input_the_test_cannot_start()
    {
        await _vm.LoadAsync();
        _vm.IsReady.ShouldBeFalse();
        _vm.CheckStatus.ShouldContain("No MIDI input");
        _vm.StartCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task The_saved_input_is_opened_and_hardware_compensation_is_shown()
    {
        await LoadWithInputAsync();
        _input.OpenPort.ShouldBe("Alesis 3");
        _vm.IsReady.ShouldBeTrue();
        _vm.Devices.ShouldBe("Input: Alesis 3 · Output: Fake");
        _vm.OutputLatencyText.ShouldBe("6.0 ms");
        _vm.InputLatency.ShouldBe(""); // the estimate
        _vm.TotalText.ShouldBe("Hits are shifted by −9.0 ms: output −6.0 ms · MIDI −3.0 ms · fine-tune 0.0 ms");
    }

    [Fact]
    public async Task Taps_fill_the_circles_and_split_the_mean_into_hardware_and_player()
    {
        await LoadWithInputAsync();
        Tap(1, 30); // count-in: ignored
        double[] offsets = [13, 16, 11, 15, 18, 12, 14, 17, 12, 14];
        for (var i = 0; i < offsets.Length; i++)
            Tap(4 + i, offsets[i]);
        _vm.Circles[0].Caption.ShouldBe("count-in");
        _vm.Circles[4].ShouldSatisfyAllConditions(c => c.IsHit.ShouldBeTrue(), c => c.Caption.ShouldBe("+13 ms"));
        _vm.MeanText.ShouldBe("+14.2 ms");
        _vm.MeanHint.ShouldBe("mean · hits arrive late");
        _vm.SpreadText.ShouldBe("2.3 ms · consistent ✓");
        _vm.ValidText.ShouldBe("10 / 12");
        _vm.SplitText.ShouldBe("+14.2 ms: ≈ +9.0 ms hardware, ≈ +5.2 ms you (you play late)");
        _vm.Dots.Count.ShouldBe(10);
        _vm.MeanLeft.ShouldBe((14.2 + 60) / 120 * LatencyViewModel.PlotWidth, 0.01);
    }

    [Fact]
    public async Task Apply_all_moves_the_players_part_into_the_fine_tune()
    {
        await LoadWithInputAsync();
        for (var i = 0; i < 8; i++)
            Tap(4 + i, 14);
        await _vm.ApplyAllCommand.ExecuteAsync(null);
        _vm.FineTuneMs.ShouldBe(-5); // −(14 − 6 − 3)
        (await _devices.GetLatencyAsync("Alesis 3")).FineTuneMs.ShouldBe(-5);
        _vm.TotalText.ShouldStartWith("Hits are shifted by −14.0 ms");
    }

    [Fact]
    public async Task Input_latency_and_fine_tune_are_saved_per_input()
    {
        await LoadWithInputAsync();
        _vm.InputLatency = "4.5";
        (await _devices.GetLatencyAsync("Alesis 3")).InputLatencyMs.ShouldBe(4.5);
        _vm.InputLatencyHint.ShouldContain("Your value");
        await _vm.NudgeCommand.ExecuteAsync("1");
        await _vm.NudgeCommand.ExecuteAsync("1");
        _vm.FineTuneMs.ShouldBe(2);
        _vm.TotalText.ShouldBe("Hits are shifted by −8.5 ms: output −6.0 ms · MIDI −4.5 ms · fine-tune +2.0 ms");
        await _vm.ResetFineTuneCommand.ExecuteAsync(null);
        _vm.FineTuneMs.ShouldBe(0);
        _vm.InputLatency = "";
        (await _devices.GetLatencyAsync("Alesis 3")).InputLatencyMs.ShouldBeNull(); // back to the estimate
        _midi.InputLatencyMs.ShouldBe(MidiService.DefaultInputLatencyMs);
    }

    [Fact]
    public async Task The_test_plays_plain_clicks_and_ends_on_the_apply_step()
    {
        _store.Save(_store.Load() with { Metronome = new() { Subdivision = Audio.Subdivision.Sixteenths, CountInBars = 2, Enabled = false } });
        await LoadWithInputAsync();
        var run = _vm.StartCommand.ExecuteAsync(null);
        _vm.IsPlayStep.ShouldBeTrue();
        _vm.IsRunning.ShouldBeTrue();
        await Eventually.True(() => _audio.IsPlaying, "playback did not start");
        _audio.Timeline!.TempoMap.TempoAt(0).ShouldBe(90);
        _audio.Timeline.Measures.Count.ShouldBe(4); // 16 clicks
        Tap(5, 10);
        _vm.StopTestCommand.Execute(null);
        await run;
        _vm.IsRunning.ShouldBeFalse();
        _vm.IsApplyStep.ShouldBeTrue();
    }

    [Fact]
    public async Task A_test_without_hits_goes_back_to_the_check()
    {
        await LoadWithInputAsync();
        var run = _vm.StartCommand.ExecuteAsync(null);
        await Eventually.True(() => _audio.IsPlaying, "playback did not start");
        _vm.StopTestCommand.Execute(null);
        await run;
        _vm.IsCheckStep.ShouldBeTrue();
        _vm.CheckStatus.ShouldContain("No hits");
    }

    [Fact]
    public async Task Hit_time_subtracts_output_and_input_latency_and_adds_the_fine_tune()
    {
        var engine = await _audio.EnsureEngineAsync();
        var qpc = System.Diagnostics.Stopwatch.GetTimestamp();
        var raw = _audio.SongMsAt(qpc)!.Value;
        _audio.HitMs(qpc, inputLatencyMs: 3, fineTuneMs: 2)!.Value.ShouldBe(raw - 6 - 3 + 2, 0.001);
        engine.ShouldNotBeNull();
    }
}
