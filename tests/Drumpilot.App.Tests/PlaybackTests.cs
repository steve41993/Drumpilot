using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

public sealed class PlaybackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeAudioOutput _output = new();

    public void Dispose() => TempDirectory.Delete(_dir);

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    [Fact]
    public async Task Without_a_chosen_output_the_Windows_default_plays()
    {
        var audio = new AudioService(_output, Store);
        var play = audio.PlayAsync(SampleSongs.RockGrooveWithFill());
        await Eventually.True(() => audio.IsPlaying, "playback did not start");
        _output.Started.ShouldHaveSingleItem().Driver.ShouldBe(AudioOutputSettings.WindowsDefault); // #107: nothing to set up
        audio.Stop();
        await play;
    }

    [Fact]
    public async Task Playing_counts_in_from_before_the_song_with_the_metronome_on_the_mixer()
    {
        Store.Save(new AppSettings { Audio = new() { Driver = "Fake" }, Metronome = new() { CountInBars = 2, Volume = 0.5f } });
        var audio = new AudioService(_output, Store);
        var play = audio.PlayAsync(SampleSongs.RockGrooveWithFill());
        await Eventually.True(() => audio.IsPlaying, "playback did not start");

        var engine = _output.Engine!;
        engine.Transport.IsPlaying.ShouldBeTrue();
        engine.Transport.Ticks.ShouldBe(-2 * TimeSignature.FourFour.TicksPerMeasure, 1); // two bars of count-in
        engine.Mixer.Channels.Select(c => c.Name).ShouldBe(["Metronome", "Drums", "Band", "Kit"]); // the band is silent without an imported song (#62)
        engine.Mixer.Channels[3].Muted.ShouldBeTrue(); // the kit through Drumpilot is off by default (#75)
        engine.Mixer.Channels[0].Volume.ShouldBe(0.5f);
        engine.Mixer.Channels[1].Muted.ShouldBeFalse(); // drum playback is on by default

        audio.Stop();
        await play;
        engine.Transport.IsPlaying.ShouldBeFalse();
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.85)]
    public async Task The_metronome_clicks_on_after_the_count_in(double tempo)
    {
        // Owner on 0.1.15.2: the count-in was heard, then no click. Only the metronome sounds here (drum playback off).
        Store.Save(new AppSettings
        {
            Audio = new() { Driver = "Fake" }, Metronome = new() { Enabled = true, CountInBars = 1 }, DrumPlayback = new() { Enabled = false },
        });
        var audio = new AudioService(_output, Store);
        audio.TempoFactor = tempo;
        var play = audio.PlayAsync(SampleSongs.RockGrooveWithFill());
        await Eventually.True(() => audio.IsPlaying, "playback did not start");
        var engine = _output.Engine!;
        var buffer = new float[2 * 128];
        var peaks = new List<(double Tick, float Peak)>();
        while (engine.Transport.Ticks < 2 * TimeSignature.FourFour.TicksPerMeasure)
        {
            var tick = engine.Transport.Ticks;
            engine.Read(buffer);
            peaks.Add((tick, buffer.Max(Math.Abs)));
        }
        audio.Stop();
        await play;

        peaks.Where(p => p.Tick < 0).Max(p => p.Peak).ShouldBeGreaterThan(0.01f, "the count-in was not heard");
        for (var beat = 0; beat < 8; beat++) // every beat of the first two bars
        {
            var from = beat * Ticks.PerQuarter;
            peaks.Where(p => p.Tick >= from - 10 && p.Tick < from + Ticks.PerQuarter / 2).Max(p => p.Peak)
                .ShouldBeGreaterThan(0.01f, $"no click on beat {beat + 1} after the count-in");
        }
    }

    [Fact]
    public async Task Playback_waits_for_the_backing_track_at_a_new_tempo()
    {
        // #165: a run at a tempo without a stretched copy yet (back from Perform to the practice tempo) started at once, the
        // recording silent until the copy was made and joining bars later. Now the count-in starts with the copy in place.
        Store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var audio = new AudioService(_output, Store);
        await audio.EnsureEngineAsync();
        var song = SampleSongs.RockGrooveWithFill();
        var random = new Random(165);
        var recording = new BackingTrack([.. Enumerable.Range(0, 2 * 48000 * 60).Select(_ => (float)(random.NextDouble() - 0.5))], 48000); // a minute
        audio.UseBackingTrack(recording, song);
        audio.TempoFactor = 0.8; // the copy is made in the background (a moment for a song)
        var play = audio.PlayAsync(song);
        await Eventually.True(() => audio.IsPlaying, "playback did not start");
        (recording.Preparing, recording.Factor, audio.BackingPreparing).ShouldBe((false, 0.8, false));
        audio.Stop();
        await play;
    }

    [Fact]
    public async Task A_muted_backing_track_is_not_stretched_until_it_is_heard()
    {
        // #190: muted, a new tempo neither stretches it nor delays the start; heard again, it is stretched, with progress.
        Store.Save(new AppSettings { Audio = new() { Driver = "Fake" }, DrumPlayback = new() { BackingEnabled = false } });
        var audio = new AudioService(_output, Store);
        await audio.EnsureEngineAsync();
        var song = SampleSongs.RockGrooveWithFill();
        var random = new Random(190);
        var recording = new BackingTrack([.. Enumerable.Range(0, 2 * 48000 * 60).Select(_ => (float)(random.NextDouble() - 0.5))], 48000);
        audio.UseBackingTrack(recording, song);
        var progress = new List<double>();
        audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioService.BackingProgress))
                lock (progress)
                    progress.Add(audio.BackingProgress);
        };

        audio.TempoFactor = 0.8;
        await audio.PrepareStretchAsync();
        (recording.Preparing, recording.Factor, audio.BackingPreparing).ShouldBe((true, 1.0, false)); // silent, not stretched
        var play = audio.PlayAsync(song);
        await Eventually.True(() => audio.IsPlaying, "playback waited for a backing track nobody hears");
        audio.Stop();
        await play;

        Store.Save(Store.Load() with { DrumPlayback = Store.Load().DrumPlayback with { BackingEnabled = true } }); // unmuted
        audio.DrumPlaybackSettingsChanged(Store.Load().DrumPlayback);
        await Eventually.True(() => recording.Factor == 0.8 && !recording.Preparing && !audio.BackingPreparing, "heard again, it was not stretched");
        lock (progress)
            progress.ShouldContain(p => p > 0); // the progress was reported
    }

    [Fact]
    public async Task A_perform_run_silences_only_the_drums()
    {
        // #40: the player plays the drums. #167: the metronome (and the rest) stays as the mixer has it.
        Store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var audio = new AudioService(_output, Store) { MetronomeMuted = true };
        var play = audio.PlayAsync(SampleSongs.RockGrooveWithFill());
        await Eventually.True(() => audio.IsPlaying, "playback did not start");
        var (metronome, drums) = (_output.Engine!.Mixer.Channels[0], _output.Engine.Mixer.Channels[1]);
        (metronome.Muted, drums.Muted).ShouldBe((true, false));

        audio.DrumsSilent = true;
        (metronome.Muted, drums.Muted).ShouldBe((true, true));
        audio.MetronomeMuted = false;
        (metronome.Muted, drums.Muted).ShouldBe((false, true));
        audio.DrumsSilent = false;
        (metronome.Muted, drums.Muted).ShouldBe((false, false));
        audio.Stop();
        await play;
    }

    [Fact]
    public void Card_changes_are_saved_and_the_volume_reaches_the_running_metronome()
    {
        var audio = new AudioService(_output, Store);
        var card = new PlaybackSettingsViewModel(Store, audio);
        card.SelectedSound = card.Sounds.Single(s => s.Value == ClickSound.Cowbell);
        card.SelectedSubdivision = card.Subdivisions.Single(s => s.Value == Subdivision.Eighths);
        card.SelectedCountIn = card.CountIns.Single(s => s.Value == 2);
        card.SpokenCountIn = true;
        card.MetronomeVolume = 40;

        var saved = Store.Load().Metronome;
        saved.ShouldBe(new MetronomeSettings { Sound = ClickSound.Cowbell, Subdivision = Subdivision.Eighths, CountInBars = 2, SpokenCountIn = true, Volume = 0.4f });
        new PlaybackSettingsViewModel(Store, audio).SelectedSound.Value.ShouldBe(ClickSound.Cowbell); // reloaded
        card.IsCustomSound.ShouldBeFalse();
        card.SelectedSound = card.Sounds.Single(s => s.Value == ClickSound.Custom);
        card.IsCustomSound.ShouldBeTrue();
        card.CustomSoundName.ShouldBe("No file chosen");
    }
}

/// <summary>#63, #65: the backing track plays with its song and follows the practice tempo.</summary>
public sealed class BackingPlaybackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeAudioOutput _output = new();

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task A_new_practice_tempo_stretches_the_backing_track()
    {
        Directory.CreateDirectory(_dir);
        var wav = Path.Combine(_dir, "backing.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(wav, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            writer.WriteSamples(new float[2 * 48000], 0, 2 * 48000);
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var audio = new AudioService(_output, store);
        var song = SampleSongs.RockGrooveWithFill();
        await audio.SetBackingAsync(wav, song, 250);
        var backing = audio.Backing.ShouldNotBeNull();
        (backing.OffsetMs, backing.Factor).ShouldBe((250.0, 1.0));
        _output.Engine!.Mixer.Channels.Select(c => c.Name).ShouldContain("Backing");

        audio.TempoFactor = 0.5;
        await Eventually.True(() => backing.Factor == 0.5 && !audio.BackingPreparing, "the backing track was not stretched");
        audio.TempoFactor = 1;
        await Eventually.True(() => backing.Factor == 1);
        audio.TempoFactor = 0.5; // kept: no new stretch
        await Eventually.True(() => backing.Factor == 0.5);

        await audio.SetBackingAsync(null, null, 0);
        audio.Backing.ShouldBeNull();
        _output.Engine!.Mixer.Channels.Select(c => c.Name).ShouldNotContain("Backing");
    }
}
