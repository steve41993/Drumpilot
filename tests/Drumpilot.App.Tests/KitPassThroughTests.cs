using System.Diagnostics;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>#75: the kit heard through Drumpilot.</summary>
public sealed class KitPassThroughTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly FakeAudioOutput _output = new();

    public KitPassThroughTests() => _store = new SettingsStore(Path.Combine(_dir, "settings.json"));

    public void Dispose() => TempDirectory.Delete(_dir);

    // A hit right now by the engine's clock. These tests render far faster than real time, so the clock runs about 40 times too fast:
    // stamped with the real time, a pause of 15 ms before the hit put it more than a second ahead, where nothing was heard any more.
    private static KitEvent Hit(Audio.AudioEngine engine, int raw, int normalized) =>
        new(KitEventKind.Hit, engine.Clock.QpcAt(engine.StreamFrame), 38, raw, new MappedPad(DrumInstrument.Snare), normalized);

    private static KitEvent Snare(Audio.AudioEngine engine, int velocity = 100) => Hit(engine, velocity, velocity);

    // Renders the engine buffer by buffer, as the driver would, until something is heard (or a second has passed).
    private static bool Heard(Audio.AudioEngine engine)
    {
        var buffer = new float[256];
        for (var i = 0; i < 375; i++)
        {
            engine.Read(buffer);
            if (buffer.Any(s => Math.Abs(s) > 1e-3f))
                return true;
        }
        return false;
    }

    [Fact]
    public async Task Switched_on_the_kit_sounds_through_the_output()
    {
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true } });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        var engine = _output.Engine.ShouldNotBeNull(); // the output starts for the kit, without anything playing
        await Eventually.True(() => audio.KitReady, "The kit's sounds were not rendered.");
        engine.Mixer.Channels.ShouldContain(c => c.Name == "Kit" && !c.Muted);

        Heard(engine).ShouldBeFalse(); // nothing hit yet
        audio.PlayKit(Snare(engine));
        Heard(engine).ShouldBeTrue();

        audio.KitMuted = true; // the mixer's mute
        audio.PlayKit(Snare(engine));
        Heard(engine).ShouldBeFalse();
    }

    // The loudest sample of the next second.
    private static float Peak(Audio.AudioEngine engine)
    {
        var buffer = new float[256];
        var peak = 0f;
        for (var i = 0; i < 375; i++)
        {
            engine.Read(buffer);
            peak = Math.Max(peak, buffer.Max(Math.Abs));
        }
        return peak;
    }

    [Fact]
    public async Task A_hit_plays_with_the_modules_velocity_not_the_profiles_normalized_one()
    {
        _store.Save(_store.Load() with
        {
            DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = Audio.DrumPlaybackSettings.SoundFontSounds },
        });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        var engine = _output.Engine.ShouldNotBeNull();
        await Eventually.True(() => audio.KitReady, "The kit's sounds were not rendered.");

        Peak(engine).ShouldBe(0f); // the output runs a while (its clock), nothing hit yet
        audio.PlayKit(Hit(engine, 100, 100));
        var loud = Peak(engine);
        loud.ShouldBeGreaterThan(1e-3f);
        audio.PlayKit(Hit(engine, 100, 5)); // a profile's learned range made it soft: the module's velocity still plays
        Peak(engine).ShouldBe(loud, loud * 0.05f);
        audio.PlayKit(Hit(engine, 30, 100));
        Peak(engine).ShouldBeLessThan(loud * 0.8f);
    }

    [Fact]
    public async Task Switched_off_nothing_starts_and_hits_stay_silent()
    {
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        _output.Engine.ShouldBeNull();
        audio.PlayKit(new KitEvent(KitEventKind.Hit, Stopwatch.GetTimestamp(), 38, 100, new MappedPad(DrumInstrument.Snare), 100)); // no engine: ignored
        audio.KitReady.ShouldBeFalse();
    }

    // A one-sound kit: a loud snare (a plain tone) on note 38.
    private string SnareKit(string sfz = "<region> key=38 sample=snare.wav")
    {
        Directory.CreateDirectory(_dir);
        using (var writer = new NAudio.Wave.WaveFileWriter(Path.Combine(_dir, "snare.wav"), NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 1)))
            for (var i = 0; i < 4800; i++)
                writer.WriteSample(0.9f * MathF.Sin(i * 0.1f));
        var path = Path.Combine(_dir, "kit.sfz");
        File.WriteAllText(path, sfz);
        return path;
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task A_sample_kit_plays_the_songs_drums_and_the_hits()
    {
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = SnareKit() } });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        var engine = _output.Engine.ShouldNotBeNull();
        await Eventually.True(() => audio.KitReady, "The kit was not loaded.");
        audio.KitError.ShouldBeNull();
        engine.Mixer.Channels.Single(c => c.Name == "Drums").Source.ShouldBeOfType<Audio.KitTrack>();
        Heard(engine).ShouldBeFalse(); // the output runs a while (its clock), nothing hit yet
        audio.PlayKit(Snare(engine, 127));
        Heard(engine).ShouldBeTrue();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_synth_renders_the_songs_drums_only_while_they_are_heard_from_it()
    {
        // #206: with a sample kit the kit track plays the song's drums; the synth used to render the song in the background anyway.
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitPath = SnareKit() } });
        var audio = new AudioService(_output, _store);
        var song = SampleSongs.RockGrooveWithFill();
        var play = audio.PlayAsync(song);
        await Eventually.True(() => audio.IsPlaying, "The song did not start.");
        audio.SynthSong.ShouldBeNull();

        _store.Save(_store.Load() with { DrumPlayback = _store.Load().DrumPlayback with { KitPath = Audio.DrumPlaybackSettings.SoundFontSounds } });
        audio.KitSourceChanged(); // the SoundFont's synth plays them now
        audio.SynthSong.ShouldBeSameAs(song);
        audio.Stop();
        await play;
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_built_in_kit_plays_by_default_with_a_sound_for_every_key()
    {
        File.Exists(AudioService.BuiltInKit).ShouldBeTrue();
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true } });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        var engine = _output.Engine.ShouldNotBeNull();
        engine.Mixer.Channels.Single(c => c.Name == "Drums").Source.ShouldBeOfType<Audio.KitTrack>();
        await Eventually.True(() => audio.KitReady, "The built-in kit was not loaded.");
        audio.KitError.ShouldBeNull();

        // Every key Drumpilot plays sounds: the kit's own, the rest (cowbell, clap …) from the SoundFont.
        var keys = Notation.DrumKitLayout.Weinberg.Glyphs.Select(g => g.MidiNote).Distinct().ToList();
        var kit = Audio.SfzKit.Load(AudioService.BuiltInKit, 48000, keys, TestContext.Current.CancellationToken);
        kit.Keys.Count.ShouldBeGreaterThanOrEqualTo(keys.Count - 4);
        var full = AudioService.WithSoundFont(kit, File.ReadAllBytes(AudioService.DefaultSoundFont), keys);
        full.Keys.Keys.Order().ShouldBe(keys.Order());
        full.Keys[38].Length.ShouldBeGreaterThanOrEqualTo(10); // velocity layers × round robins
    }

    [Fact]
    public async Task The_soundfont_can_be_chosen_instead_of_a_kit()
    {
        _store.Save(_store.Load() with
        {
            DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = Audio.DrumPlaybackSettings.SoundFontSounds },
        });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        _output.Engine.ShouldNotBeNull().Mixer.Channels.Single(c => c.Name == "Drums").Source.ShouldBeOfType<Audio.DrumPlayback>();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task A_kit_without_drum_sounds_says_why_and_the_soundfont_plays()
    {
        _store.Save(_store.Load() with { DrumPlayback = new Audio.DrumPlaybackSettings { KitEnabled = true, KitPath = SnareKit("<region> key=90 sample=snare.wav") } });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        var engine = _output.Engine.ShouldNotBeNull();
        await Eventually.True(() => audio.KitError is not null, "The kit's problem was not reported.");
        audio.KitError!.ShouldContain("no drum sounds");
        await Eventually.True(() => engine.Mixer.Channels.Single(c => c.Name == "Drums").Source is Audio.DrumPlayback, "The SoundFont did not take over.");
        await Eventually.True(() => audio.KitReady, "The SoundFont's sounds were not rendered.");
    }
}
