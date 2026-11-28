using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

public sealed class EditorPlaybackTests : IDisposable
{
    private const long Q = Ticks.PerQuarter;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly CommandRegistry _commands = new();
    private readonly FakeAudioOutput _output = new();
    private readonly AudioService _audio;
    private readonly EditorPageViewModel _editor;

    public EditorPlaybackTests()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(new AppSettings { Audio = new() { Driver = "Fake" }, Metronome = new() { CountInBars = 1 } });
        _audio = new AudioService(_output, store);
        _editor = new EditorPageViewModel(_commands, new NotationPreferences(store), TestLibrary.Create(_dir), new StubDialogs(), _audio);
        _editor.Load(new Song
        {
            Metadata = new SongMetadata("t"),
            Measures = [new Measure { Notes = [new Note(0, DrumInstrument.Kick)] }, new Measure(), new Measure()],
        });
    }

    public void Dispose()
    {
        _audio.Dispose();
        TempDirectory.Delete(_dir);
    }

    private void Run(string id) => _commands.Get($"editor.{id}").Execute();

    private async Task WaitPlaying()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!_editor.IsPlaying)
        {
            // #125: a guard against a hang, with what the audio service is doing.
            waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20), $"playback did not start (busy {_audio.IsBusy}, audio playing {_audio.IsPlaying}, error {_audio.Error})");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Space_plays_the_current_bar_with_count_in_and_stops_again()
    {
        Run("nextBar");
        Run("playBar");
        await WaitPlaying();
        var transport = _output.Engine!.Transport;
        transport.Ticks.ShouldBe(4 * Q - 4 * Q, 1); // one bar of count-in in front of bar 2 (tick 3840)
        var position = _audio.HeardPosition(); // #103: counting in, the position stays on the start bar
        position.IsCountingIn.ShouldBeTrue();
        position.CountInBeat.ShouldBe(1);
        position.Tick.ShouldBe(4 * Q);
        transport.State.IsLooping.ShouldBeFalse();
        Run("playBar");
        _editor.IsPlaying.ShouldBeFalse();
    }

    [Fact]
    public async Task Ctrl_Space_plays_the_whole_exercise_from_the_start()
    {
        Run("nextBar");
        Run("playSong");
        await WaitPlaying();
        _audio.HeardPosition().Tick.ShouldBe(0); // counting in in front of bar 1, not the current bar 2
        Run("playSong");
        _editor.IsPlaying.ShouldBeFalse();
    }

    [Fact]
    public async Task The_play_button_plays_the_chosen_mode_and_shortcuts_choose_it_too()
    {
        _editor.PlayModeLabel.ShouldBe("Play bar");
        _editor.PlayModes.Select(m => (m.Label, m.Gesture)).ShouldBe([("Play bar", "Space"), ("Play from bar", "Shift+Space"), ("Play song", "Ctrl+Space")]);
        Run("nextBar");
        _editor.SelectPlayModeCommand.Execute(EditorPlayMode.Song);
        _editor.PlayModeLabel.ShouldBe("Play song");
        _editor.PlayCommand.Execute(null); // the command runs until playback stops
        await WaitPlaying();
        _audio.HeardPosition().Tick.ShouldBeLessThan(4 * Q); // the whole exercise from bar 1, not bar 2 (a busy machine may have played a little)
        _editor.PlayCommand.Execute(null); // the command runs until playback stops
        _editor.IsPlaying.ShouldBeFalse();

        Run("playAll");
        await WaitPlaying();
        _editor.PlayMode.ShouldBe(EditorPlayMode.FromBar); // the button shows the last used mode
        Run("playBar"); // stops; the mode stays
        _editor.PlayMode.ShouldBe(EditorPlayMode.FromBar);
    }

    [Fact]
    public async Task Stop_and_play_again_at_once_keeps_playing()
    {
        // #125: the stopped run ends after the next one started (as on a busy machine); it must not clear the new run's state.
        var first = _editor.PlayBarCommand.ExecuteAsync(null);
        await WaitPlaying();
        _editor.PlayBarCommand.Execute(null); // stop
        _ = _editor.PlayFromBarCommand.ExecuteAsync(null); // and play again before the first run has wound down
        await first;
        await WaitPlaying();
        _editor.IsPlaying.ShouldBeTrue();
        _editor.PlayFromBarCommand.Execute(null);
    }

    [Fact]
    public async Task L_loops_the_bar_also_while_it_plays()
    {
        Run("loop");
        _editor.IsLooping.ShouldBeTrue();
        Run("playBar");
        await WaitPlaying();
        var transport = _output.Engine!.Transport;
        transport.State.LoopStart.ShouldBe(0);
        transport.State.LoopEnd.ShouldBe(transport.FrameAtTick(4 * Q)); // bar 1
        Run("loop");
        transport.State.IsLooping.ShouldBeFalse(); // switched off while playing
        Run("playBar");
    }

    [Fact]
    public async Task Edits_while_playing_reach_the_playing_song_and_the_grid_follows_the_sound()
    {
        Run("playAll");
        await WaitPlaying();
        _editor.BeginStroke(0, 2);
        _editor.EndStroke();
        _audio.Song.ShouldBe(_editor.Song); // the edit is heard at once

        var timeline = _audio.Timeline;
        _output.Engine!.Transport.SeekToTick(4 * Q + Q); // as if the sound had reached beat 2 of bar 2
        _editor.UpdatePlayback();
        _editor.BarText.ShouldBe("2 / 3"); // the editor follows the bar that plays
        _audio.Timeline.ShouldBeSameAs(timeline); // following a bar is no edit: no reload, which glitched at every bar line
        Run("cursorRight");
        _audio.Timeline.ShouldBeSameAs(timeline);
        _editor.PlayStep.ShouldBe(4); // 16th grid: step 4 is beat 2
        Run("playAll");
    }
}
