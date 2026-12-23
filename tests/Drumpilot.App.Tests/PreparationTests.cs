using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#234: Play waits until everything heard is ready, shows what it waits for, and can be cancelled or started at once.</summary>
public sealed class PreparationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeAudioOutput _output = new();
    private readonly CommandRegistry _commands = new();
    private readonly SettingsStore _store;
    private readonly MainWindowViewModel _main;
    private readonly TaskCompletionSource _driver = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PreparationTests()
    {
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        _main = new MainWindowViewModel(new SettingsPageViewModel(_store, _ => { }, _output, new FakeMidiInput(), new MemoryDeviceStore()), _commands,
            TestLibrary.Create(_dir));
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private PlayPageViewModel Play => _main.Play;
    private AudioService Audio => _main.Play.Audio;

    private void Run(string id) => _commands.Get(id).Execute();

    private Song Open()
    {
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Rock Groove", LibraryItemType.Song);
        return Play.Song!;
    }

    // A recording whose stretched copy takes a moment to make.
    private static BackingTrack Recording(int seconds = 60)
    {
        var random = new Random(234);
        return new BackingTrack([.. Enumerable.Range(0, 2 * 48000 * seconds).Select(_ => (float)(random.NextDouble() - 0.5))], 48000);
    }

    [Fact]
    public async Task The_card_says_what_play_waits_for_and_goes_when_it_starts()
    {
        Open();
        _output.Starting = _driver.Task; // an ASIO driver that takes its time
        var play = Play.PlayStopCommand.ExecuteAsync(null);
        (Play.IsPreparing, Play.IsPlaying, Play.ShowsStop, Play.ShowsPlay).ShouldBe((true, false, true, false));
        var card = Play.Preparation.ShouldNotBeNull();
        await Eventually.True(() => card.IsShown, "the card did not show");
        (card.Detail, card.IsIndeterminate, card.CanSkip, card.HasFailed).ShouldBe((Resources.Strings.PreparingOutput, true, false, false));
        Audio.SkipPreparing(); // nothing plays without an output
        Play.IsPreparing.ShouldBeTrue();

        _driver.SetResult();
        await Eventually.True(() => Play.IsPlaying, "playback did not start");
        await Eventually.True(() => !card.IsShown, "the card stayed");
        Play.IsPreparing.ShouldBeFalse();
        Audio.Stop();
        await play;
    }

    [Fact]
    public async Task Escape_and_a_second_play_cancel_the_preparation_and_the_view_stays()
    {
        Open();
        _output.Starting = _driver.Task;
        var play = Play.PlayStopCommand.ExecuteAsync(null);
        Run("play.back");
        await play;
        (Play.IsPreparing, Play.IsPlaying, _main.IsPlayOpen, Audio.DrumsSilent).ShouldBe((false, false, true, false));

        play = Play.PlayStopCommand.ExecuteAsync(null);
        Play.IsPreparing.ShouldBeTrue();
        await Play.PlayStopCommand.ExecuteAsync(null);
        await play;
        _driver.SetResult(); // the driver is there at last: nothing starts by itself
        await Task.Delay(100, TestContext.Current.CancellationToken);
        (Play.IsPreparing, Play.IsPlaying, Audio.Starts, Play.Summary).ShouldBe((false, false, 0, null));
    }

    [Fact]
    public async Task Leaving_the_play_view_cancels_the_preparation()
    {
        Open();
        _output.Starting = _driver.Task;
        var play = Play.PlayStopCommand.ExecuteAsync(null);
        _main.Navigate(1);
        await play;
        _driver.SetResult();
        (Audio.IsPreparing, Audio.IsPlaying, Audio.Starts).ShouldBe((false, false, 0));
    }

    [Fact]
    public async Task An_output_that_does_not_start_says_why()
    {
        Open();
        _output.StartFailure = new AudioOutputException(AudioOutputError.OpenFailed, "Fake", "The device is in use.");
        await Play.PlayStopCommand.ExecuteAsync(null);
        var card = Play.Preparation.ShouldNotBeNull();
        (card.IsShown, card.HasFailed, Play.IsPlaying, Audio.Starts).ShouldBe((true, true, false, 0));
        card.ErrorText.ShouldNotBeEmpty();
        card.DismissCommand.Execute(null);
        card.IsShown.ShouldBeFalse();

        _output.StartFailure = null;
        var play = Play.PlayStopCommand.ExecuteAsync(null);
        await Eventually.True(() => Play.IsPlaying, "it did not play once the output was back");
        Audio.Stop();
        await play;
    }

    [Fact]
    public async Task A_stretch_shows_its_progress_and_start_now_plays_without_it()
    {
        await Audio.EnsureEngineAsync();
        var song = SampleSongs.RockGrooveWithFill();
        var recording = Recording(180);
        Audio.UseBackingTrack(recording, song);
        Audio.TempoFactor = 0.8;
        var play = Audio.PlayAsync(song);
        await Eventually.True(() => Audio.PreparationStep == PreparationStep.Stretch, "it did not wait for the stretch");
        (Audio.IsPreparing, Audio.CanSkipPreparing).ShouldBe((true, true));
        _main.Preparation.IsIndeterminate.ShouldBeFalse();
        await Eventually.True(() => _main.Preparation.Progress > 0, "no progress");
        Audio.SkipPreparing();
        await Eventually.True(() => Audio.IsPlaying, "it did not start");
        (Audio.IsPreparing, recording.Factor).ShouldBe((false, 1.0)); // the copy is still being made
        Audio.Stop();
        (await play).ShouldBeFalse();
        await Audio.SetBackingAsync(null, null, 0); // takes the copy being made with it
        Audio.BackingPreparing.ShouldBeFalse();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task Reading_the_recording_and_stretching_it_are_two_steps()
    {
        // Pressed while the file is still being read, the card went on saying so while the copy for the tempo was made.
        var wav = Path.Combine(_dir, "long.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(wav, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            writer.WriteSamples(new float[2 * 48000 * 120], 0, 2 * 48000 * 120);
        await Audio.EnsureEngineAsync();
        var song = SampleSongs.RockGrooveWithFill();
        await Audio.PrepareAsync(song); // the clicks are made
        Audio.TempoFactor = 0.8;
        var steps = new List<PreparationStep>();
        Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioService.PreparationStep))
                lock (steps)
                    steps.Add(Audio.PreparationStep);
        };
        var load = Audio.SetBackingAsync(wav, song, 0);
        (await Audio.PrepareAsync(song)).ShouldBeTrue();
        await load;
        lock (steps)
            steps.ShouldBe([PreparationStep.Recording, PreparationStep.Stretch, PreparationStep.None]);
        Audio.Backing!.Factor.ShouldBe(0.8);
    }

    [Fact]
    public async Task Playing_waits_for_the_songs_recording_to_be_looked_up()
    {
        await Audio.EnsureEngineAsync();
        var song = SampleSongs.RockGrooveWithFill();
        var lookup = new TaskCompletionSource();
        Audio.SongComing(song, lookup.Task, Task.CompletedTask);
        var play = Audio.PlayAsync(song);
        await Eventually.True(() => Audio.PreparationStep == PreparationStep.Song, "it did not wait for the lookup");
        Audio.IsPreparing.ShouldBeTrue();
        lookup.SetException(new IOException("gone")); // the song plays without it
        await Eventually.True(() => Audio.IsPlaying, "it did not start");
        Audio.Stop();
        await play;
    }

    [Fact]
    public async Task What_is_ready_starts_without_a_preparation()
    {
        await Audio.EnsureEngineAsync();
        var song = Open();
        await Audio.PrepareAsync(song);
        var steps = 0;
        Audio.PropertyChanged += (_, e) => steps += e.PropertyName == nameof(AudioService.IsPreparing) ? 1 : 0;
        (await Audio.PrepareAsync(song)).ShouldBeTrue();
        steps.ShouldBe(0);
    }

    [Fact]
    public async Task An_older_songs_recording_does_not_replace_the_newer_ones()
    {
        // The first song's file fails after the second was opened: neither its error nor its (missing) track may count.
        _output.Starting = _driver.Task;
        var first = Audio.SetBackingAsync(Path.Combine(_dir, "missing.mp3"), SampleSongs.RockGrooveWithFill(), 0);
        var song = SampleSongs.RockGrooveWithFill();
        var recording = Recording(1);
        Audio.UseBackingTrack(recording, song);
        _driver.SetResult();
        await first;
        Audio.Backing.ShouldBe(recording);
        Audio.BackingError.ShouldBeEmpty();
        Audio.BackingSong.ShouldBeSameAs(song);
    }

    [Fact]
    public async Task A_held_space_does_not_cancel_what_it_started_but_a_second_press_does()
    {
        Open();
        _output.Starting = _driver.Task;
        Run("play.toggle");
        Run("play.toggle"); // Windows repeats the held key
        Play.IsPreparing.ShouldBeTrue();
        Play.ReleaseHold();
        Run("play.toggle");
        Play.IsPreparing.ShouldBeFalse();
        Run("play.toggle"); // still down
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Audio.Starts.ShouldBe(0);
        Audio.Stop();
        _driver.SetResult();
    }

    [Fact]
    public async Task Wait_mode_switched_on_meanwhile_starts_at_once()
    {
        Open();
        _output.Starting = _driver.Task; // it does not wait for the output either: it plays nothing
        var play = Play.PlayStopCommand.ExecuteAsync(null);
        Play.WaitMode = true;
        await play;
        (Play.IsPreparing, Play.IsPlaying, Audio.IsPlaying).ShouldBe((false, true, false));
        await Play.PlayStopCommand.ExecuteAsync(null);
        Play.IsPlaying.ShouldBeFalse();
        _driver.SetResult();
    }

    [Fact]
    public async Task A_new_loop_while_the_next_round_is_prepared_starts_over_there()
    {
        _store.Save(_store.Load() with { Metronome = new() { CountInBars = 1 } });
        var song = Open();
        await Audio.EnsureEngineAsync();
        await Audio.SetBackingAsync(null, song, 0);
        Audio.UseBackingTrack(Recording(180), song);
        Play.Playback.CountInEveryLoop = true;
        Play.Loop = new PlayLoop(0, 0, null);
        Play.PlayStopCommand.Execute(null);
        await Eventually.True(() => Audio.IsPlaying, "it did not start");
        var engine = _output.Engine!;
        var buffer = new float[2 * 480];
        while (engine.Transport.Ticks < Play.Timeline!.Measures[1].StartTick - 240)
            engine.Read(buffer);
        Play.Bpm -= 20; // as the tempo trainer does: the next round waits for the recording at this tempo
        while (engine.Transport.Ticks < Play.Timeline.Measures[1].StartTick)
            engine.Read(buffer);
        await Eventually.True(() => Play.IsPreparing, "the next round did not wait");
        Play.PerformCommand.Execute(null);
        Play.IsPerform.ShouldBeFalse(); // not in the middle of a run

        Play.Loop = new PlayLoop(2, 2, null);
        await Eventually.True(() => Audio.IsPlaying, "the new loop did not start");
        engine.Transport.Ticks.ShouldBe(Play.Timeline.Measures[1].StartTick, 1); // a bar of count-in before bar 3
        Audio.Stop();
    }

    [Fact]
    public async Task The_band_is_there_after_a_look_at_the_settings()
    {
        // The settings opened at once after the song: its instruments were read, but not used.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Drumpilot.slnx")))
            root = root.Parent!;
        var file = Path.Combine(root.FullName, "testdata", "public", "import", "drums-and-piano.musicxml");
        var song = SampleSongs.RockGrooveWithFill();
        var id = await _main.LibraryService.AddImportedAsync(song, LibraryItemType.Song,
            new ImportSource(Path.GetFileName(file), "MusicXML", await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken), "hash"));
        _main.OpenPlay(song, "Import", LibraryItemType.Song, new PlayItem(id, null));
        _main.NavigateToSettings();
        _main.IsPlayOpen.ShouldBeFalse();
        await Eventually.True(() => Audio.Arrangement is not null, "the instruments were dropped");
    }

    [Fact]
    public async Task A_recording_cancelled_before_it_began_leaves_the_bars_alone()
    {
        var editor = _main.Editor;
        _main.NavigateTo(editor);
        var before = editor.Song;
        editor.RecordAdds = false; // Replace would clear the bars it passed
        _output.Starting = _driver.Task;
        var record = editor.RecordCommand.ExecuteAsync(null);
        await Eventually.True(() => Audio.IsPreparing, "it did not prepare");
        await editor.RecordCommand.ExecuteAsync(null);
        await record;
        _driver.SetResult();
        editor.IsRecording.ShouldBeFalse();
        editor.Song.ShouldBeSameAs(before);
    }
}
