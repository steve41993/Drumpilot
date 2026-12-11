using System.Diagnostics;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>#110: a VST3 instrument as the drum sounds.</summary>
[Collection(nameof(VstInstrumentTests))] // a real plug-in is heavy: no timing-sensitive tests beside it
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class VstInstrumentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly FakeAudioOutput _output = new();

    public VstInstrumentTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private static KitEvent Snare() => new(KitEventKind.Hit, Stopwatch.GetTimestamp(), 38, 110, new MappedPad(DrumInstrument.Snare), 110);

    [Fact]
    public async Task A_file_that_is_no_plugin_says_why_and_the_sounds_take_over()
    {
        var path = Path.Combine(_dir, "Broken.vst3");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        await Should.ThrowAsync<InvalidDataException>(() => Audio.VstPlugin.LoadAsync(path, 48000));

        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = path } });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        await Eventually.True(() => audio.KitError is not null, "The plug-in's problem was not reported.");
        audio.KitError!.ShouldStartWith("Broken");
        await Eventually.True(() => audio.KitReady, "The SoundFont's sounds did not take over.");
        _output.Engine!.Mixer.Channels.ShouldNotContain(c => c.Name == "Drum plug-in");
    }

    [Fact]
    public async Task A_start_with_a_plugin_waits_for_it_also_when_it_fails() // #197: the splash waits for it
    {
        var path = Path.Combine(_dir, "Broken.vst3");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        var drums = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = path };
        AudioService.StartPlugin(drums).ShouldBe(path);
        AudioService.StartPlugin(drums with { KitEnabled = false }).ShouldBeNull(); // the engine starts at the first play then
        AudioService.StartPlugin(drums with { KitPath = Path.Combine(_dir, "Gone.vst3") }).ShouldBeNull();
        AudioService.StartPlugin(drums with { KitPath = null }).ShouldBeNull();

        _store.Save(_store.Load() with { DrumPlayback = drums });
        var audio = new AudioService(_output, _store);
        await audio.WhenKitStartedAsync(); // nothing started yet
        _ = audio.StartKitAsync();
        await audio.WhenKitStartedAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        audio.KitError.ShouldNotBeNull(); // done waiting: the SoundFont's sounds play instead
        audio.VstLoading.ShouldBeFalse();
    }

    [Fact]
    public void The_songs_drums_go_to_the_plugin_on_the_modules_own_notes()
    {
        var roland = MappingPresets.RolandVDrums.Profile;
        Note Of(DrumInstrument instrument, Zone zone = Zone.Default, Articulation articulation = Articulation.None) =>
            new(0, instrument, zone, Dynamic.Normal, articulation);

        AudioService.ModuleNote(Of(DrumInstrument.Tom2), roland).ShouldBe(45); // not General MIDI's 48, Roland's tom 1
        AudioService.ModuleNote(Of(DrumInstrument.Snare, Zone.Rim), roland).ShouldBe(40);
        AudioService.ModuleNote(Of(DrumInstrument.Ride, Zone.Edge), roland).ShouldBe(51); // no edge row: the ride's own note
        AudioService.ModuleNote(Of(DrumInstrument.HiHat), roland).ShouldBe(42);
        AudioService.ModuleNote(Of(DrumInstrument.HiHat, articulation: Articulation.Open), roland).ShouldBe(46);
        AudioService.ModuleNote(Of(DrumInstrument.Cowbell), roland).ShouldBeNull(); // the General MIDI key plays

        // The pedal's position goes before each hi-hat note, on the profile's controller.
        AudioService.PedalValue(Of(DrumInstrument.HiHat, articulation: Articulation.Open), roland).ShouldBe(0);
        AudioService.PedalValue(Of(DrumInstrument.HiHat), roland).ShouldBe(127);
        AudioService.PedalValue(Of(DrumInstrument.HiHat, articulation: Articulation.HalfOpen), roland).ShouldBeInRange(1, roland.HiHatOpenBelow - 1);
        AudioService.PedalValue(Of(DrumInstrument.Snare), roland).ShouldBe(-1);
    }

    [Fact]
    public void With_the_plugins_own_map_the_song_plays_its_main_articulations_and_the_kit_is_read_by_drum()
    {
        // #230: the Superior Drummer 3 preset, for a kit set to the plug-in's default map.
        var sd3 = MappingPresets.SuperiorDrummer3.Profile;
        Note Of(DrumInstrument instrument, Zone zone = Zone.Default, Articulation articulation = Articulation.None) =>
            new(0, instrument, zone, Dynamic.Normal, articulation);
        var song = new[]
        {
            Of(DrumInstrument.Kick), Of(DrumInstrument.Snare), Of(DrumInstrument.Snare, Zone.Rim), Of(DrumInstrument.Snare, Zone.CrossStick),
            Of(DrumInstrument.HiHat), Of(DrumInstrument.HiHat, articulation: Articulation.Open), Of(DrumInstrument.HiHatPedal),
            Of(DrumInstrument.Tom1), Of(DrumInstrument.Tom2), Of(DrumInstrument.FloorTom), Of(DrumInstrument.Crash1),
            Of(DrumInstrument.Ride), Of(DrumInstrument.Ride, Zone.Bell),
        };
        song.Select(n => AudioService.ModuleNote(n, sd3)).ShouldBe([36, 38, 40, 37, 42, 46, 44, 48, 47, 43, 49, 51, 53]);

        // The kit's hits: articulations count as their drum, a trigger leaves open or closed to the pedal, chokes are not hits.
        sd3.Map(82).ShouldBe(new MappedPad(DrumInstrument.Tom1)); // racktom 1 rimshot
        sd3.Map(45).ShouldBe(new MappedPad(DrumInstrument.Tom2)); // racktom 3
        sd3.Map(73).ShouldBe(new MappedPad(DrumInstrument.FloorTom)); // floortom 2 rimshot
        sd3.Map(71).ShouldBe(new MappedPad(DrumInstrument.Snare, Zone.Rim)); // rim only
        sd3.Map(86).ShouldBe(new MappedPad(DrumInstrument.Crash1)); // cymbal 1
        sd3.Map(117).ShouldBe(new MappedPad(DrumInstrument.Ride, Zone.Bell));
        sd3.Map(23).ShouldBe(new MappedPad(DrumInstrument.HiHatPedal)); // open pedal
        var hiHat = sd3.Find(8).ShouldNotBeNull();
        (hiHat.Pad.Instrument, hiHat.IsOpenNote(8), hiHat.IsOpenNote(16)).ShouldBe((DrumInstrument.HiHat, false, true));
        foreach (var choke in new[] { 50, 54, 56, 58, 83, 94, 95, 106, 107, 118 })
            sd3.Map(choke).ShouldBeNull($"mute hit {choke}");
    }

    [Fact]
    public void Installed_plugins_are_found_in_the_system_folder() =>
        Audio.VstPlugin.Installed().ShouldAllBe(p => p.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase));

    // With a real plug-in (heavy: seconds and up to a GB): set DRUMPILOT_VST to its .vst3 path to run it.
    [Fact]
    public async Task An_installed_plugin_plays_the_hits_on_its_own_channel_after_the_strips()
    {
        var plugin = Environment.GetEnvironmentVariable("DRUMPILOT_VST");
        Assert.SkipWhen(string.IsNullOrEmpty(plugin) || !Audio.VstPlugin.IsPlugin(plugin), "DRUMPILOT_VST names no .vst3 plug-in");
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = plugin } });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        await Eventually.True(() => audio.VstName is not null, "The plug-in was not loaded.", 60_000);
        audio.KitError.ShouldBeNull();
        var engine = _output.Engine!;
        engine.Mixer.Channels[^1].Name.ShouldBe("Drum plug-in"); // after the Drums and Kit strips, which feed it

        // Hit the snare every half second until it sounds (the plug-in may still be streaming its samples).
        var buffer = new float[256];
        var heard = false;
        for (var i = 0; i < 375 * 30 && !heard; i++)
        {
            if (i % 188 == 0)
            {
                audio.PlayKit(Snare()); // ignored: the plug-in gets the module's MIDI
                audio.PlayKitMidi(new MidiMessage(Stopwatch.GetTimestamp(), 0x99, 38, 110));
                audio.PlayKitMidi(new MidiMessage(Stopwatch.GetTimestamp(), 0x89, 38, 0));
            }
            engine.Read(buffer);
            heard = buffer.Any(s => Math.Abs(s) > 1e-3f);
            if (i % 94 == 0)
                await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        heard.ShouldBeTrue();
        (await audio.ShowVstEditorAsync()).ShouldBeTrue();

        // Its state (the kit chosen in it) round-trips.
        var loaded = audio.LoadedVst.ShouldNotBeNull();
        var state = await loaded.GetStateAsync();
        state.Length.ShouldBeGreaterThan(8);
        await loaded.SetStateAsync(state);
    }

    // #200 with a real plug-in (DRUMPILOT_VST): two instances have their own channels and volumes; one shared instance plays at the
    // Kit volume, which the Drums strip then has too.
    [Fact]
    public async Task The_same_plugin_plays_on_one_instance_or_two_with_real_volumes()
    {
        var plugin = Environment.GetEnvironmentVariable("DRUMPILOT_VST");
        Assert.SkipWhen(string.IsNullOrEmpty(plugin) || !Audio.VstPlugin.IsPlugin(plugin), "DRUMPILOT_VST names no .vst3 plug-in");
        var drums = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = plugin, Volume = 0.5f, KitVolume = 0.9f, KitOwnInstance = true };
        _store.Save(_store.Load() with { DrumPlayback = drums });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        await audio.WhenKitStartedAsync().WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
        audio.KitError.ShouldBeNull();
        var engine = _output.Engine!;
        audio.KitVst.ShouldNotBeNull().ShouldNotBe(audio.LoadedVst); // two instances
        engine.Mixer.Channels.TakeLast(2).Select(c => (c.Name, c.Volume)).ShouldBe([("Drum plug-in", 0.5f), ("Kit plug-in", 0.9f)]);
        audio.KitVstName.ShouldNotBeNull();

        _store.Save(_store.Load() with { DrumPlayback = drums with { KitOwnInstance = false } }); // one instance for both
        audio.KitSourceChanged();
        await Eventually.True(() => audio.KitVst is null, "The kit's own instance was not let go.");
        engine.Mixer.Channels.ShouldNotContain(c => c.Name == "Kit plug-in");
        engine.Mixer.Channels[^1].Name.ShouldBe("Drum plug-in");
        engine.Mixer.Channels[^1].Volume.ShouldBe(0.9f); // the Kit volume, linked
        engine.Mixer.Channels.First(c => c.Name == "Drums").Volume.ShouldBe(0.9f);
        (await audio.ShowVstEditorAsync(kit: true)).ShouldBeTrue(); // the shared instance's window
    }
}

[CollectionDefinition(nameof(VstInstrumentTests), DisableParallelization = true)]
public sealed class VstInstrumentTestGroup;
