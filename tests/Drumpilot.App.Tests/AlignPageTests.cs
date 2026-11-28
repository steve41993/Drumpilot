using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#64: pinning bars of a song to its recording, saved with the library item.</summary>
public sealed class AlignPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    public void Dispose() => TempDirectory.Delete(_dir);

    private bool _closed;
    private readonly StubDialogs _dialogs = new();

    // A song with a 20 s silent recording that starts 500 ms in, open on the alignment page.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task<(LibraryService Library, AudioService Audio, AlignPageViewModel Page, int Id, Song Song)> OpenAsync()
    {
        Directory.CreateDirectory(_dir);
        var wav = Path.Combine(_dir, "backing.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(wav, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            writer.WriteSamples(new float[2 * 48000 * 20], 0, 2 * 48000 * 20);
        var library = TestLibrary.Create(_dir);
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var audio = new AudioService(new FakeAudioOutput(), store);
        var song = SampleSongs.RockGrooveWithFill();
        var id = await library.AddAsync(song, LibraryItemType.Song);
        (await library.AttachBackingAsync(id, wav)).ShouldBeTrue();
        (await library.SetBackingOffsetAsync(id, 500)).ShouldBeTrue();
        var page = new AlignPageViewModel(new CommandRegistry(), library, _dialogs, audio, () => _closed = true);

        await page.OpenAsync(id, (await library.LoadAsync(id))!, (await library.FindAsync(id))!.Backing!);
        return (library, audio, page, id, song);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Pinned_bars_set_the_start_and_tempo_and_are_saved()
    {
        var (library, audio, page, id, song) = await OpenAsync();
        page.Track.ShouldNotBeNull();
        page.BarLines[0].AudioMs.ShouldBe(500, 0.01);
        var notated = new Timeline(song);
        var bar2 = notated.TempoMap.ToSeconds(notated.Measures[2].StartTick) * 1000;

        page.Pin(0, 1000); // one pin: only the start moves
        page.BarLines[0].AudioMs.ShouldBe(1000, 0.01);
        page.BarLines[2].AudioMs.ShouldBe(1000 + bar2, 0.01);
        page.AlignedSong.PlayedTempo.ShouldBeNull();
        page.StartText.ShouldContain("0:01.000");

        page.Pin(2, 1000 + bar2 * 1.1); // the recording is slower: the song follows it
        page.BarLines[2].AudioMs.ShouldBe(1000 + bar2 * 1.1, 0.1);
        page.BarLines[1].IsAnchor.ShouldBeFalse();
        page.BarLines[2].IsAnchor.ShouldBeTrue();
        page.AlignedSong.PlayedTempo.ShouldNotBeNull();
        page.NudgeBy(10); // the selected pin
        page.Anchors.Single(a => a.Bar == 2).AudioMs.ShouldBe(Math.Round(1000 + bar2 * 1.1, 1) + 10, 0.01);

        page.TapAt(notated.Measures[1].StartTick + 20); // a tap near the downbeat of bar 2 pins it
        page.Anchors.Select(a => a.Bar).ShouldBe([0, 1, 2]);
        page.TapAt(notated.Measures[1].StartTick + song.Measures[0].Length * 0.75); // nearer bar 3: it moves, a bar is never pinned twice
        page.Anchors.Count.ShouldBe(3);
        page.RemoveAnchorCommand.Execute(page.Anchors.Single(a => a.Bar == 1));
        page.Anchors.Select(a => a.Bar).ShouldBe([0, 2]);

        await page.SaveCommand.ExecuteAsync(null);
        _closed.ShouldBeTrue();
        var saved = (await library.FindAsync(id))!.Backing!;
        saved.OffsetMs.ShouldBe(1000, 0.01);
        saved.Anchors.Select(a => a.Bar).ShouldBe(page.Anchors.Select(a => a.Bar));
        await audio.SetBackingAsync(null, null, 0);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Cancel_asks_before_dropping_changes_and_reset_starts_over_after_asking()
    {
        // #181: Cancel (and Esc) is easily hit by accident, so it asks when the alignment changed; Reset removes every pin.
        var (library, audio, page, id, _) = await OpenAsync();
        await page.CancelCommand.ExecuteAsync(null);
        (_closed, _dialogs.Asked.Count).ShouldBe((true, 0)); // nothing changed: it closes at once
        _closed = false;

        page.Pin(0, 1000);
        page.Pin(2, 6000);
        page.HasChanges.ShouldBeTrue();
        _dialogs.Answer = DialogChoice.Cancel; // keep aligning
        await page.CancelCommand.ExecuteAsync(null);
        _closed.ShouldBeFalse();
        _dialogs.Asked[^1].ShouldBe(new DialogRequest("Unsaved changes", "The alignment has changed. Save it before closing?", "Save alignment",
            "Discard", "Keep aligning"));

        await page.ResetAlignmentCommand.ExecuteAsync(null); // answered "Cancel": nothing happens
        page.Anchors.Count.ShouldBe(2);
        _dialogs.Answer = DialogChoice.Primary;
        await page.ResetAlignmentCommand.ExecuteAsync(null);
        _dialogs.Asked[^1].Title.ShouldBe("Reset the alignment?");
        (page.Anchors.Count, page.Speed, page.Result.OffsetMs).ShouldBe((0, 1.0, 0.0));
        (await library.FindAsync(id))!.Backing!.OffsetMs.ShouldBe(500); // not saved yet

        _dialogs.Answer = DialogChoice.Secondary; // discard
        await page.CancelCommand.ExecuteAsync(null);
        _closed.ShouldBeTrue();
        (await library.FindAsync(id))!.Backing!.OffsetMs.ShouldBe(500);
        await audio.SetBackingAsync(null, null, 0);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Play_and_stop_with_the_same_button()
    {
        // #138: the second press stops the playback the first one started.
        var (_, audio, page, _, _) = await OpenAsync();
        page.PlayStopCommand.Execute(null);
        await Eventually.True(() => page.IsPlaying && audio.IsPlaying, "did not start");
        page.PlayStopCommand.CanExecute(null).ShouldBeTrue();
        page.PlayStopCommand.Execute(null);
        await Eventually.True(() => !page.IsPlaying && !audio.IsPlaying, "did not stop");
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_relative_speed_moves_the_bars_after_the_pin_and_is_saved()
    {
        // #139: bar 1 pinned, the speed lines up the rest; saved with the alignment.
        var (library, _, page, id, song) = await OpenAsync();
        var notated = new Timeline(song);
        var bar4 = notated.TempoMap.ToSeconds(notated.Measures[4].StartTick) * 1000;
        page.Pin(0, 1000);
        page.ChangeSpeedCommand.Execute("-1");
        page.ChangeSpeedCommand.Execute("-0.01");
        page.Speed.ShouldBe(0.9899, 1e-9);
        page.BarLines[0].AudioMs.ShouldBe(1000, 0.01);
        page.BarLines[4].AudioMs.ShouldBe(1000 + bar4 / 0.9899, 0.01);
        page.SpeedText.ShouldContain(98.99.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture));
        page.AlignedSong.PlayedTempo.ShouldNotBeNull();

        await page.SaveCommand.ExecuteAsync(null);
        (await library.FindAsync(id))!.Backing!.Speed.ShouldBe(0.9899, 1e-9);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task A_click_in_the_waveform_sets_where_playback_starts_and_jumps_while_playing()
    {
        // #140: the song starts 500 ms into the recording; bar 3 (index 2) starts 5 s later at 96 BPM.
        var (_, audio, page, _, song) = await OpenAsync();
        var notated = new Timeline(song);
        var bar2 = notated.Measures[2].StartTick;
        page.TickAt(500 + notated.TempoMap.ToSeconds(bar2) * 1000).ShouldBe(bar2);
        page.TickAt(0).ShouldBe(0); // before the song: its start

        page.JumpTo(500 + notated.TempoMap.ToSeconds(bar2) * 1000);
        page.CursorMs.ShouldNotBeNull();
        page.PlayStopCommand.Execute(null);
        await Eventually.True(() => audio.IsPlaying && audio.HeardTick() >= bar2, "did not play from the cursor");
        var bar5 = notated.Measures[5].StartTick;
        page.JumpTo(500 + notated.TempoMap.ToSeconds(bar5) * 1000);
        await Eventually.True(() => audio.HeardTick() >= bar5, "did not jump");
        page.PlayStopCommand.Execute(null);
        await Eventually.True(() => !audio.IsPlaying);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_notation_shows_the_bars_of_the_waveform_and_a_click_on_a_bar_starts_there()
    {
        // #145: the written song under the waveform; its view follows the waveform, a bar click sets the play cursor.
        var (_, _, page, _, song) = await OpenAsync();
        page.NotationSong.Measures.Count.ShouldBe(song.Measures.Count);
        page.Notated.Measures.Count.ShouldBe(new Timeline(song).Measures.Count);
        page.ViewStartMs = page.BarLines[3].AudioMs;
        page.ViewTick.ShouldBe(page.Notated.Measures[3].StartTick, 1);
        page.JumpToBar(2);
        page.CursorMs.ShouldBe(page.BarLines[page.Notated.Measures.ToList().FindIndex(m => m.WrittenIndex == 2)].AudioMs);
        page.CursorTick.ShouldNotBeNull();
        page.HeardTick.ShouldBeNull();
    }
}
