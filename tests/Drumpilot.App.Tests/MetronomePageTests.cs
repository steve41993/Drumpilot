using System.Diagnostics;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

/// <summary>#148: the free-play metronome.</summary>
public sealed class MetronomePageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeAudioOutput _output = new();
    private readonly SettingsStore _store;

    public MetronomePageTests()
    {
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    public async Task It_loops_an_empty_bar_of_the_metre_at_the_tempo_of_the_beat_note()
    {
        var audio = new AudioService(_output, _store);
        var page = new MetronomePageViewModel(audio, _store) { Numerator = 6, Denominator = 8, Bpm = 120 };
        var bar = page.Bar();
        bar.InitialTempoBpm.ShouldBe(60); // 120 eighths a minute are 60 quarters
        bar.Measures.ShouldHaveSingleItem().TimeSignature.ShouldBe(new TimeSignature(6, 8));
        page.Beats.Count.ShouldBe(6);
        page.Beats[0].IsAccent.ShouldBeTrue();

        page.ToggleCommand.Execute(null);
        page.ToggleCommand.CanExecute(null).ShouldBeTrue(); // Stop stays clickable while it plays
        await Eventually.True(() => audio.IsPlaying, "the metronome did not start");
        page.IsRunning.ShouldBeTrue();
        _output.Engine!.Transport.State.IsLooping.ShouldBeTrue();
        audio.Song!.Metadata.Title.ShouldBe(page.Title);

        // A song that starts playing ends it.
        page.Update();
        var song = audio.PlayAsync(SampleSongs.RockGrooveWithFill());
        await Eventually.True(() => audio.IsPlaying && audio.Song?.Metadata.Title == "Rock Groove with Fill", "the song did not start");
        page.Update();
        page.IsRunning.ShouldBeFalse();
        audio.Stop();
        await song;
    }

    [Fact]
    public void Tap_tempo_takes_the_last_taps_and_a_pause_starts_over()
    {
        var page = new MetronomePageViewModel(new AudioService(_output, _store), _store);
        var start = Stopwatch.GetTimestamp();
        long At(double seconds) => start + (long)(seconds * Stopwatch.Frequency);
        page.Tap(At(0));
        page.Tap(At(0.5));
        page.Tap(At(1.0));
        page.Bpm.ShouldBe(120);
        page.Tap(At(4.0)); // after a pause
        page.Tap(At(4.75));
        page.Bpm.ShouldBe(80);
    }

    [Fact]
    public void Its_settings_are_remembered_and_kept_in_range()
    {
        var page = new MetronomePageViewModel(new AudioService(_output, _store), _store) { Bpm = 87, Numerator = 7, Accent = false };
        page.Bpm = 999;
        page.Bpm.ShouldBe(MetronomePageViewModel.MaxBpm);
        page.Bpm = 87;
        var again = new MetronomePageViewModel(new AudioService(_output, _store), _store);
        (again.Bpm, again.Numerator, again.Accent).ShouldBe((87, 7, false));
        again.Beats.ShouldAllBe(b => !b.IsAccent);
    }
}
