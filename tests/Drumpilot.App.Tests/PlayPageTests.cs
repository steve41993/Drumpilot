using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

public sealed class PlayPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly CommandRegistry _commands = new();
    private readonly MainWindowViewModel _main;

    public PlayPageTests()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _main = new MainWindowViewModel(new SettingsPageViewModel(store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()), _commands, TestLibrary.Create(_dir));
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private PlayPageViewModel Play => _main.Play;

    private void Run(string id) => _commands.Get(id).Execute();

    private void Open() => _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Rock Groove", LibraryItemType.Song);

    [Fact]
    public void The_play_view_fills_the_window_with_its_own_shortcuts_and_navigation_leaves_it()
    {
        Open();
        _main.ShowPlayInWindow.ShouldBeTrue();
        _main.CurrentPage.ShouldBe(Play);
        _main.ActiveScope.ShouldBe(CommandScope.Play);
        Play.SongTitle.ShouldBe("Rock Groove");
        Play.TypeText.ShouldBe("Song");

        _main.Navigate(3); // Ctrl+3: the editor
        _main.IsPlayOpen.ShouldBeFalse();
        _main.CurrentPage.ShouldBe(_main.Editor);
    }

    [Fact]
    public void Escape_goes_back_when_stopped_and_the_pop_out_keeps_the_main_window_free()
    {
        Open();
        Run("play.popOut");
        _main.IsPlayPoppedOut.ShouldBeTrue();
        _main.ShowPlayInWindow.ShouldBeFalse();
        _main.CurrentPage.ShouldBe(_main.Library); // the main window shows the library again
        _main.Navigate(2);
        _main.IsPlayOpen.ShouldBeTrue(); // a popped-out play view stays open

        Run("play.back");
        _main.IsPlayOpen.ShouldBeFalse();
        _main.IsPlayPoppedOut.ShouldBeFalse();
    }

    [Fact]
    public void Tempo_keys_change_the_practice_tempo_relative_to_the_song()
    {
        Open();
        Play.Bpm.ShouldBe(96);
        Run("play.tempoDown");
        Run("play.tempoDown");
        Play.Bpm.ShouldBe(94);
        Play.Audio.TempoFactor.ShouldBe(94 / 96.0, 1e-9);
        Play.PercentText.ShouldBe($"{97.9:0} % of 96");
        for (var i = 0; i < 400; i++)
            Run("play.tempoUp");
        Play.Bpm.ShouldBe(PlayPageViewModel.MaxBpm);
    }

    [Fact]
    public void Settings_opened_from_the_play_view_lead_back_to_it()
    {
        // #117: gear button / Ctrl+, from the play view, then the button or Esc back, with song, tempo and bar kept.
        Open();
        Run("play.tempoUp");
        Run("play.nextBar");
        var cursor = Play.CursorTick;
        Run("app.settings");
        _main.CurrentPage.ShouldBe(_main.Settings);
        _main.ActiveScope.ShouldBe(CommandScope.Settings);
        _main.Settings.CanReturnToPlay.ShouldBeTrue();

        Run("settings.back"); // Esc
        _main.ShowPlayInWindow.ShouldBeTrue();
        Play.SongTitle.ShouldBe("Rock Groove");
        Play.Bpm.ShouldBe(97);
        Play.CursorTick.ShouldBe(cursor);
        _main.Settings.CanReturnToPlay.ShouldBeFalse();
        Run("play.back"); // Esc again: leaving the play view lands where it was opened from, not in the settings
        _main.CurrentPage.ShouldBe(_main.Library);

        // Opened from elsewhere, or after leaving the settings, there is no way back.
        Run("app.settings");
        _main.Navigate(1);
        _main.Navigate(5);
        _main.Settings.CanReturnToPlay.ShouldBeFalse();
        Run("settings.back");
        _main.IsPlayOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task The_way_back_from_the_settings_brings_the_songs_mix_back()
    {
        // #166 (owner: practice view → settings → back): the settings play the default volumes, and the way back used to keep them,
        // so the song's mix was gone (and with it the instruments' volume sliders).
        var library = _main.LibraryService;
        var id = await library.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        await Eventually.True(() => _main.Library.Entry(id) is not null);
        _main.OpenPlay((await library.LoadAsync(id))!, "Rock Groove", LibraryItemType.Song, PlayItem.From(_main.Library.Entry(id)!));
        Play.Mixer.Strips[1].Volume = 30; // the drums, in the song's mix
        Play.Audio.Mix!.Drums.Volume.ShouldBe(0.3, 1e-9);

        Run("app.settings");
        Play.Audio.Mix.ShouldBeNull(); // the default volumes outside the song
        Run("settings.back");
        Play.Audio.Mix.ShouldNotBeNull().Drums.Volume.ShouldBe(0.3, 1e-9);
        Play.Audio.BackingPart.ShouldBe(BackingPart.Mix);
        Play.Mixer.IsSongMix.ShouldBeTrue();
    }

    [Fact]
    public void The_tempo_can_be_typed()
    {
        // #116: 80 → 120 without forty clicks; applied with Enter / focus loss, clamped, anything else restores it.
        Open();
        Play.BpmText.ShouldBe("96");
        Play.BpmText = "120";
        Play.Bpm.ShouldBe(96); // typing alone does not apply it
        Play.CommitBpmText();
        Play.Bpm.ShouldBe(120);
        Play.Audio.TempoFactor.ShouldBe(120 / 96.0, 1e-9);

        Play.BpmText = "999";
        Play.CommitBpmText();
        Play.Bpm.ShouldBe(PlayPageViewModel.MaxBpm);
        Play.BpmText.ShouldBe("300");

        Play.BpmText = "fast";
        Play.CommitBpmText();
        Play.BpmText.ShouldBe("300");

        Run("play.tempoDown");
        Play.BpmText.ShouldBe("299"); // the box follows the − / + keys
    }

    [Fact]
    public void Position_and_beat_light_follow_the_cursor()
    {
        Open();
        const long Q = Ticks.PerQuarter;
        Play.UpdateFrame(new PlaybackPosition(4 * Q + 2 * Q + 10), playing: true); // bar 2, just after beat 3
        Play.PositionText.ShouldBe("Bar 2 · beat 3");
        Play.Pulse.ShouldBe(BeatPulse.Beat);
        Play.UpdateFrame(new PlaybackPosition(8 * Q + 5), playing: true); // bar 3, beat 1: the accent light
        Play.Pulse.ShouldBe(BeatPulse.Accent);
        Play.UpdateFrame(new PlaybackPosition(8 * Q + Q / 2), playing: true); // between beats: dark
        Play.Pulse.ShouldBe(BeatPulse.None);
        Play.UpdateFrame(new PlaybackPosition(4 * Q, CountInBeat: 4, CountInPhase: 0.05), playing: true); // last count-in beat, cursor on bar 2
        Play.PositionText.ShouldBe("Count-in · 4");
        Play.Pulse.ShouldBe(BeatPulse.Beat);
    }

    [Fact]
    public void Arrow_keys_move_the_start_bar_while_stopped()
    {
        Open();
        Run("play.nextBar");
        Run("play.nextBar");
        Play.CursorTick.ShouldBe(8 * Ticks.PerQuarter);
        Run("play.previousBar");
        Play.CursorTick.ShouldBe(4 * Ticks.PerQuarter);
        Run("play.restart");
        Play.CursorTick.ShouldBe(0);
    }

    [Fact]
    public async Task The_play_button_also_stops_while_playing()
    {
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        Open();
        Play.PlayStopCommand.Execute(null);
        await Eventually.True(() => Play.IsPlaying, "playback did not start");
        Play.PlayStopCommand.CanExecute(null).ShouldBeTrue(); // #102: an async command used to disable itself while running
        Play.PlayStopCommand.Execute(null);
        Play.IsPlaying.ShouldBeFalse();
    }

    [Fact]
    public void Ctrl_P_in_the_editor_practises_the_edited_exercise()
    {
        _main.Navigate(3);
        _main.Editor.SongTitle = "My groove";
        Run("editor.practise");
        _main.IsPlayOpen.ShouldBeTrue();
        Play.SongTitle.ShouldBe("My groove");
        Play.Song.ShouldBe(_main.Editor.Song); // also unsaved
    }

    [Fact]
    public void The_mixer_unfolds_with_a_strip_per_channel_each_with_mute_and_solo()
    {
        Open();
        Run("play.mixer");
        Play.Mixer.IsOpen.ShouldBeTrue();
        var (metronome, drums) = (Play.Mixer.Strips[0], Play.Mixer.Strips[1]);
        (metronome.CanSolo, drums.CanSolo).ShouldBe((true, true)); // #166: every strip

        drums.Volume = 55;
        Play.Playback.DrumsVolume.ShouldBe(55); // the same setting as the playback card
        drums.IsMuted = true;
        Play.Playback.DrumsEnabled.ShouldBeFalse();
        drums.IsSolo = true;
        Play.Audio.DrumsSolo.ShouldBeTrue();
        metronome.IsSolo = true; // the metronome alone, when soloed too (it ignores the others' solo otherwise)
        Play.Audio.MetronomeSolo.ShouldBeTrue();
        metronome.IsSolo = false;
        metronome.IsMuted = true;
        Play.Audio.MetronomeMuted.ShouldBeTrue();
        Play.Playback.MetronomeVolume = 30; // changed in the card: the strip follows
        metronome.Volume.ShouldBe(30);

        // #75: the kit's strip while the kit is heard through Drumpilot.
        Play.Mixer.Strips.ShouldNotContain(s => s.Name == "Kit");
        Play.Playback.KitEnabled = true;
        var kit = Play.Mixer.Strips.Single(s => s.Name == "Kit");
        kit.Volume = 40;
        Play.Playback.KitVolume.ShouldBe(40);
        kit.IsMuted = true;
        Play.Audio.KitMuted.ShouldBeTrue();
        Play.Playback.KitEnabled = false;
        Play.Mixer.Strips.ShouldNotContain(s => s.Name == "Kit");
    }

    [Fact]
    public void Metronome_toggles_change_the_shared_settings()
    {
        Open();
        var on = Play.Playback.MetronomeEnabled;
        Run("play.metronome");
        Play.Playback.MetronomeEnabled.ShouldBe(!on);
        Play.CycleSubdivisionCommand.Execute(null);
        Play.SubdivisionLabel.ShouldBe("♪ 8ths");
        Play.CycleCountInCommand.Execute(null);
        Play.CountInLabel.ShouldBe("Count-in 2 bars");
    }

    [Fact]
    public void Perform_plays_at_the_goal_tempo_locked_and_is_judged_at_Pro()
    {
        // #40: a technique performs at its BPM goal; tempo, jumps and difficulty are fixed until Practice again.
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(1, 100));
        Play.Bpm.ShouldBe(60); // the tempo progression starts at 60 (#56)
        Play.ChangeTempo(20); // practising at 80
        Run("play.mode");
        Play.IsPerform.ShouldBeTrue();
        (Play.Bpm, Play.CanChangeTempo).ShouldBe((100, false));
        Play.Feedback.Settings.ShouldBe(Core.Judging.JudgingSettings.Pro with { Strictness = Strictness.Strict }); // a technique: strict (#47)
        Play.DifficultyText.ShouldBe("Pro");

        Run("play.tempoUp");
        Play.BpmText = "150";
        Play.CommitBpmText();
        var difficulty = Play.Difficulty.Difficulty;
        Run("play.difficulty");
        (Play.Bpm, Play.BpmText, Play.Difficulty.Difficulty).ShouldBe((100, "100", difficulty));

        Run("play.mode");
        (Play.IsPerform, Play.Bpm).ShouldBe((false, 80)); // back to the practice tempo
        Play.Feedback.Settings.ShouldBe(Play.Difficulty.Settings with { Strictness = Strictness.Strict });

        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Song", LibraryItemType.Song, new PlayItem(2, 100));
        Play.IsPerform.ShouldBeFalse(); // a new song opens in Practice
        Run("play.mode");
        Play.Bpm.ShouldBe((int)SampleSongs.RockGrooveWithFill().InitialTempoBpm); // songs perform at their original tempo
    }

    [Fact]
    public async Task A_perform_run_stops_with_Esc_at_once_but_with_Space_only_when_held()
    {
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        Open();
        Play.Playback.MetronomeEnabled = false; // switched off for practice
        Run("play.mode");
        Play.MetronomeOn.ShouldBeFalse(); // #167: Perform keeps the metronome as it is
        Play.StopHoldTime = TimeSpan.FromMilliseconds(60);
        await StartAsync();
        Play.Audio.DrumsSilent.ShouldBeTrue(); // the notated drums are silent
        Play.Mixer.Strips[1].IsSilenced.ShouldBeTrue(); // and the mixer says so
        Run("play.metronome");
        Play.MetronomeOn.ShouldBeTrue(); // and can be switched in a run
        Run("play.mode");
        Play.IsPerform.ShouldBeTrue(); // the mode does not change during a run

        Run("play.toggle"); // a tap: released at once
        Play.IsHolding.ShouldBeTrue();
        Play.ReleaseHold();
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Play.IsPlaying.ShouldBeTrue();

        // Held: Space sends key repeats every ~30 ms while it is down. #151: after the hold stopped the run they must not start it again.
        Run("play.toggle");
        var start = Environment.TickCount64;
        while (Play.IsPlaying && Environment.TickCount64 - start < 30_000 || Environment.TickCount64 - start < 600)
        {
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Run("play.toggle"); // a key repeat
        }
        Play.IsPlaying.ShouldBeFalse();
        Play.ReleaseHold();
        Play.ShowsSummary.ShouldBeFalse(); // a stopped Perform run is not graded
        await Eventually.True(() => !Play.Audio.DrumsSilent); // the editor and previews keep their sound
        Play.Mixer.Strips[1].IsSilenced.ShouldBeFalse();

        await StartAsync();
        Run("play.back");
        Play.IsPlaying.ShouldBeFalse();
        _main.IsPlayOpen.ShouldBeTrue(); // Esc stopped the run, the view stays
    }

    // The groove (bars 1–2, played twice), the fill and the ending: six played bars.
    private void OpenWithSections() => _main.OpenPlay(SampleSongs.RockGrooveWithFill() with { Sections = [new Section("Groove", 0, 1), new Section("Fill", 2, 3)] },
        "Rock Groove", LibraryItemType.Song);

    [Fact]
    public void A_click_on_a_bar_goes_there_nearest_the_cursor_and_not_in_Perform()
    {
        // #153: played bars 0–3 are the groove twice (written 0, 1, 0, 1), 4–5 the fill (written 2, 3).
        OpenWithSections();
        var bars = Play.Timeline!.Measures;
        Play.JumpToWrittenBar(2);
        Play.CursorTick.ShouldBe(bars[4].StartTick);
        Play.JumpToWrittenBar(0); // the groove's second time is nearer
        Play.CursorTick.ShouldBe(bars[2].StartTick);
        Play.JumpToWrittenBar(9); // no such bar
        Play.CursorTick.ShouldBe(bars[2].StartTick);

        Run("play.mode");
        Play.JumpToWrittenBar(3);
        Play.CursorTick.ShouldBe(0); // a Perform run is the whole song
    }

    [Fact]
    public void The_loop_is_a_section_or_bars_set_with_A_and_B_or_dragged_and_not_in_Perform()
    {
        // #41
        OpenWithSections();
        Play.LoopText.ShouldBe("Off");
        Play.LoopSections.Select(s => s.Label).ShouldBe(["Groove · bars 1–2", "Fill · bars 5–6"]); // played bars: the groove repeats
        Run("play.loop"); // the section of the cursor
        (Play.Loop, Play.LoopText).ShouldBe((new PlayLoop(0, 1, "Groove"), "⟲ Groove · bars 1–2"));
        Play.LoopMeasures.ShouldBe([0, 1]);
        Run("play.loopSection");
        Play.Loop.ShouldBe(new PlayLoop(4, 5, "Fill"));
        Play.LoopMeasures.ShouldBe([2, 3]); // written bars
        Run("play.loop");
        Play.IsLoopOn.ShouldBeFalse();
        Run("play.loop");
        Play.Loop!.Section.ShouldBe("Fill"); // L brings the last loop back

        Run("play.nextBar"); // the cursor rests on the loop's first bar: now bar 6
        Run("play.loopStart");
        Play.LoopText.ShouldBe("⟲ A–B · bar 6");
        Run("play.previousBar");
        Run("play.previousBar");
        Run("play.loopStart");
        Play.Loop.ShouldBe(new PlayLoop(3, 5, null)); // the end stays
        Run("play.nextBar");
        Run("play.loopEnd");
        Play.LoopText.ShouldBe("⟲ A–B · bars 4–5");
        Play.LoopWrittenBars(3, 2); // dragged backwards over the fill and the ending
        Play.Loop.ShouldBe(new PlayLoop(4, 5, null));

        Run("play.mode");
        Play.LoopMeasures.ShouldBeNull(); // Perform plays the whole song
        Run("play.loop");
        Play.IsLoopOn.ShouldBeTrue(); // unchanged
        Play.LoopWrittenBars(0, 0);
        Play.Loop.ShouldBe(new PlayLoop(4, 5, null));
    }

    [Fact]
    public async Task A_loop_plays_from_its_first_bar_seamlessly_or_with_a_count_in_every_round()
    {
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        OpenWithSections();
        Run("play.loopSection"); // the groove
        Run("play.loopSection"); // the fill
        await StartAsync();
        Play.Audio.IsLooping.ShouldBeTrue();
        Play.CursorTick.ShouldBeGreaterThanOrEqualTo(Play.Timeline!.Measures[4].StartTick); // counting in before bar 5

        Play.Playback.CountInEveryLoop = true; // the other way: starts over
        await Eventually.True(() => Play.IsPlaying && !Play.Audio.IsLooping);
        Run("play.loop"); // off while playing: from the bar of the cursor, to the end
        await Eventually.True(() => Play.IsPlaying && !Play.IsLoopOn);
        Run("play.toggle");
        await Eventually.True(() => !Play.IsPlaying);
    }

    private static JudgingTally Round(bool clean)
    {
        var tally = new JudgingTally();
        tally.Add(new Judgement(clean ? Rating.Perfect : Rating.Missed, new ExpectedNote(0, 0, DrumInstrument.Snare), null, 0));
        return tally;
    }

    [Fact]
    public void The_tempo_trainer_steps_up_after_clean_loops_or_alternates_bursts()
    {
        // #42: a song (original 96 BPM) trains from 80 % when switched on; the defaults are the exercises' rule (#56).
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Song);
        Play.TrainerText.ShouldBe("Off");
        Run("play.tempoTrainer");
        Play.TrainerMode.ShouldBe(Core.Practice.TempoTrainerMode.Step);
        Play.Loop.ShouldBe(new PlayLoop(0, 5, null)); // no loop before: the whole song
        Play.TrainerText.ShouldBe("↗ +5 BPM after 5 clean loops → 96");
        Play.TrainerStatusText.ShouldBe("77 BPM · 0 of 5 clean");

        Play.Playback.TrainerCleanLoops = 2;
        Play.RoundCompleted(Round(clean: true));
        Play.RoundCompleted(Round(clean: true));
        (Play.Bpm, Play.TrainerStatusText).ShouldBe((82, "82 BPM · 0 of 2 clean"));
        Play.RoundCompleted(Round(clean: false));
        (Play.LoopRoundText, Play.TrainerStatusText).ShouldBe(("Loop 3 · 0 %", "82 BPM · 0 of 2 clean · 1 of 10 failed"));

        Play.Playback.TrainerStepBpm = 2; // saved, and the trainer starts over
        new SettingsStore(Path.Combine(_dir, "settings.json")).Load().TempoTrainer.StepBpm.ShouldBe(2);
        Play.TrainerText.ShouldBe("↗ +2 BPM after 2 clean loops → 96");
        Play.TrainerStatusText.ShouldBe("77 BPM · 0 of 2 clean");

        Play.SetTrainerModeCommand.Execute(Core.Practice.TempoTrainerMode.Burst);
        (Play.TrainerText, Play.TrainerStatusText).ShouldBe(("⇅ +10 % ↔ 96", "106 BPM · burst round"));
        Play.RoundCompleted(Round(clean: true));
        (Play.Bpm, Play.TrainerStatusText).ShouldBe((96, "96 BPM · target round"));

        Run("play.tempoTrainer");
        Play.IsTrainerOn.ShouldBeFalse();
        Run("play.mode");
        Run("play.tempoTrainer");
        Play.IsTrainerOn.ShouldBeFalse(); // not in Perform
    }

    [Fact]
    public void An_exercise_practises_with_the_tempo_progression_and_saves_each_step_passed()
    {
        // Owner (#56): from 60 BPM or the last step, +5 after 5 clean loops, −5 after 10 failed; no pass rule in Practice.
        (int Id, double Bpm)? recorded = null;
        Play.RecordClean = (id, bpm) => { recorded = (id, bpm); return Task.CompletedTask; };
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(5, 80));
        (Play.Bpm, Play.IsTrainerOn, Play.TrainerStatusText, Play.PercentText).ShouldBe((60, true, "60 BPM · 0 of 5 clean", "75 % of goal 80"));
        Play.Loop.ShouldBeNull(); // the exercise loops by itself
        for (var i = 0; i < 5; i++)
            Play.RoundCompleted(Round(clean: true));
        (Play.Bpm, recorded).ShouldBe((65, (5, 60.0)));
        (Play.TempoProgress.Left, Play.PassStatusText).ShouldBe(("best 60", "")); // no pass rule counted
        for (var i = 0; i < 10; i++)
            Play.RoundCompleted(Round(clean: false));
        Play.Bpm.ShouldBe(60);
        Play.ChangeTempo(10); // by hand: the progression goes on from 70
        Play.TrainerStatusText.ShouldBe("70 BPM · 0 of 5 clean");

        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(5, 80, BestCleanBpm: 70));
        Play.Bpm.ShouldBe(75); // one step above the last one passed
        Run("play.mode");
        Play.Bpm.ShouldBe(80); // Perform: the goal, the same as the progress shows
        Play.TempoProgress.Right.ShouldBe("goal 80");
    }


    [Fact]
    public void A_clean_loop_needs_no_wrong_hit_and_enough_perfect_notes()
    {
        // #131: every note hit is not enough; a wrong pad or too few Perfect notes keep the tempo.
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(1, 100)); // the trainer is on (#56)
        Play.Playback.TrainerCleanLoops = 1;
        static JudgingTally Tally(int perfect, int early, bool wrong = false)
        {
            var tally = new JudgingTally();
            for (var i = 0; i < perfect + early; i++)
                tally.Add(new Judgement(i < perfect ? Rating.Perfect : Rating.Early, new ExpectedNote(i, i * 250, DrumInstrument.Snare), null, i < perfect ? 0 : -45));
            if (wrong)
                tally.Add(new Judgement(Rating.Wrong, null, new PlayedHit(100, DrumInstrument.Tom1), null, JudgementReason.WrongPad));
            return tally;
        }

        Play.RoundCompleted(Tally(perfect: 10, early: 0, wrong: true));
        (Play.Bpm, Play.LoopRoundText).ShouldBe((60, "Loop 1 · 100 %"));
        Play.RoundCompleted(Tally(perfect: 7, early: 3)); // 70 % Perfect
        Play.Bpm.ShouldBe(60);
        Play.RoundCompleted(Tally(perfect: 8, early: 2));
        (Play.Bpm, Play.LoopRoundText).ShouldBe((65, "Loop 3 · 100 % ✓"));

        Play.Playback.TrainerCleanPerfectPercent = 70; // saved, and the trainer starts over
        new SettingsStore(Path.Combine(_dir, "settings.json")).Load().TempoTrainer.CleanPerfectPercent.ShouldBe(70);
        Play.RoundCompleted(Tally(perfect: 7, early: 3));
        Play.LoopRoundText.ShouldBe("Loop 4 · 100 % ✓");
    }

    [Fact]
    public async Task Wait_mode_waits_at_each_chord_until_its_pads_are_hit_and_plays_nothing()
    {
        // #43
        Open();
        Run("play.waitMode");
        Run("play.toggle");
        (Play.IsWaiting, Play.IsPlaying, Play.Audio.IsPlaying).ShouldBe((true, true, false)); // silent
        Play.WaitText.ShouldContain("Kick");
        Play.WaitText.ShouldContain("Hi-hat");
        Play.Feedback.WaitHit(new Midi.MappedPad(DrumInstrument.Tom1));
        Play.Feedback.Wrong.ShouldBe(1);
        Play.Feedback.WaitHit(new Midi.MappedPad(DrumInstrument.Kick));
        Play.CursorTick.ShouldBe(0); // the hi-hat is still missing
        Play.Feedback.WaitHit(new Midi.MappedPad(DrumInstrument.HiHat));
        Play.WaitText.ShouldBe("Play: Hi-hat"); // the next 8th
        await Eventually.True(() => Play.CursorTick > 0); // moving on at the practice tempo
        Play.CursorTick.ShouldBeLessThanOrEqualTo(480);
        Play.Feedback.Perfect.ShouldBe(2);

        Run("play.toggle"); // stops: what was played
        (Play.IsWaiting, Play.ShowsSummary).ShouldBe((false, true));
    }

    [Fact]
    public void Strictness_follows_the_practice_type_and_the_switch_sets_it_for_that_type()
    {
        // #47: techniques are judged strictly, songs leniently; Shift+D switches the type that plays (saved), not in Perform.
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique);
        (Play.IsStrict, Play.Feedback.Settings.Strictness).ShouldBe((true, Strictness.Strict));
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Song);
        (Play.IsStrict, Play.Feedback.Settings.Strictness).ShouldBe((false, Strictness.Lenient));

        Run("play.strictness");
        (Play.IsStrict, Play.Feedback.Settings.Strictness).ShouldBe((true, Strictness.Strict));
        var practice = new SettingsStore(Path.Combine(_dir, "settings.json")).Load().Practice;
        (practice.SongStrictness, practice.TechniqueStrictness).ShouldBe((Strictness.Strict, Strictness.Strict));
        Play.SetStrictnessCommand.Execute(Strictness.Lenient);
        Play.IsLenient.ShouldBeTrue();

        Play.Difficulty.SetStrictness(technique: false, Strictness.Strict); // Settings → Practice
        Play.IsStrict.ShouldBeTrue();
        Run("play.mode");
        Play.Feedback.Settings.ShouldBe(JudgingSettings.Pro with { Strictness = Strictness.Strict }); // Perform: Pro, with the type's strictness
        Run("play.strictness");
        Play.IsStrict.ShouldBeTrue(); // locked in Perform
    }

    [Fact]
    public void The_pass_rule_of_a_song_counts_clean_runs_and_records_the_best_clean_tempo()
    {
        // #53: a song (original 96 BPM), best clean 76 so far; its own rule: 2 runs in a row. Exercises use the tempo progression (#56).
        (int Id, double Bpm)? recorded = null;
        Play.RecordClean = (id, bpm) => { recorded = (id, bpm); return Task.CompletedTask; };
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Song, new PlayItem(5, null, new PassRule(Runs: 2), BestCleanBpm: 76));
        Play.GoalText.ShouldBe("Goal 96 BPM · best clean 76 BPM");
        Play.PassStatusText.ShouldBeEmpty();
        static JudgingTally Run(bool clean)
        {
            var tally = new JudgingTally();
            tally.Add(new Judgement(clean ? Rating.Perfect : Rating.Missed, new ExpectedNote(0, 0, DrumInstrument.Snare), null, clean ? 0 : null));
            return tally;
        }

        Play.ChangeTempo(-16); // 80 BPM
        Play.CountPass(Run(clean: true));
        Play.PassStatusText.ShouldBe("Pass rule: 1 of 2 clean runs at 80 BPM");
        Play.PassCardFor(80).ShouldBe(new PassCard("Pass rule at 80 BPM", "≥ 90 % accuracy and at most 0 missed, 2 runs in a row", "1 / 2 clean runs", 0.5, false));
        Play.CountPass(Run(clean: true));
        (Play.PassStatusText, recorded).ShouldBe(("✓ 80 BPM reached (pass rule)", (5, 80.0)));
        Play.GoalText.ShouldBe("Goal 96 BPM · best clean 80 BPM");
        Play.PassCardFor(84).ShouldBeNull(); // no run counted at 84

        recorded = null;
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Song, new PlayItem(5, null, new PassRule(Runs: 1), BestCleanBpm: 90));
        Play.ChangeTempo(-16); // 80, below the best clean tempo: nothing new to record
        Play.CountPass(Run(clean: true));
        recorded.ShouldBeNull();
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Song", LibraryItemType.Song);
        Play.GoalText.ShouldBe("Goal 96 BPM"); // a song: its original tempo
    }

    [Fact]
    public void An_exercise_with_its_own_strictness_is_judged_and_switched_by_it()
    {
        // #52: the library item's strictness wins over its type's; the switch then changes the item's (saved through the callback).
        (int Id, Strictness Value)? saved = null;
        Play.SaveItemStrictness = (id, s) => { saved = (id, s); return Task.CompletedTask; };
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(7, 100, Strictness: Strictness.Lenient));
        (Play.IsStrict, Play.Feedback.Settings.Strictness).ShouldBe((false, Strictness.Lenient)); // a technique, but its own lenient
        Run("play.strictness");
        (Play.IsStrict, saved).ShouldBe((true, (7, Strictness.Strict)));
        Play.Difficulty.TechniqueStrictness.ShouldBe(Strictness.Strict); // the type's default is untouched (strict anyway)
        Play.Difficulty.SongStrictness.ShouldBe(Strictness.Lenient);

        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(8, 100)); // no own strictness
        Play.IsStrict.ShouldBeTrue();
    }

    [Fact]
    public void Without_the_score_only_the_colours_remain()
    {
        // #46: S hides the counters and the score (saved); a run then ends without a summary and counts for nothing.
        var song = new Song { Metadata = new SongMetadata("one"), Measures = [new Measure { Notes = [new Note(0, DrumInstrument.Snare)] }] };
        _main.OpenPlay(song, "One", LibraryItemType.Song);
        Play.ShowsScore.ShouldBeTrue(); // a song: the run ends after its last chord
        Run("play.scoring");
        Play.ShowsScore.ShouldBeFalse();
        new SettingsStore(Path.Combine(_dir, "settings.json")).Load().Scoring.ShouldBeFalse();

        Play.WaitMode = true;
        Run("play.toggle");
        Play.Feedback.WaitHit(new Midi.MappedPad(DrumInstrument.Snare));
        Play.Feedback.Notes.Values.ShouldHaveSingleItem().Rating.ShouldBe(Rating.Perfect); // the colour is still there
        (Play.IsWaiting, Play.ShowsSummary).ShouldBe((false, false));

        Run("play.mode");
        Play.ShowsScore.ShouldBeTrue(); // Perform always scores
        Run("play.scoring");
        Play.Playback.Scoring.ShouldBeFalse(); // not switched in Perform
        Run("play.mode");
        Play.ToggleScoringCommand.Execute(null); // the "Show score" button
        Play.ShowsScore.ShouldBeTrue();
    }

    [Fact]
    public void A_wait_run_ends_after_the_last_chord_or_starts_the_loop_again()
    {
        var song = new Song { Metadata = new SongMetadata("one"), Measures = [new Measure { Notes = [new Note(0, DrumInstrument.Snare)] }] };
        _main.OpenPlay(song, "One", LibraryItemType.Song); // a technique loops anyway (#56 feedback)
        Play.WaitMode = true;
        Run("play.loop");
        Run("play.toggle");
        Play.Feedback.WaitHit(new Midi.MappedPad(DrumInstrument.Snare));
        Play.IsWaiting.ShouldBeTrue(); // the loop again
        Play.Feedback.Wait!.Current.ShouldNotBeNull();
        Run("play.loop");
        Play.IsWaiting.ShouldBeTrue(); // started over without the loop
        Play.Feedback.WaitHit(new Midi.MappedPad(DrumInstrument.Snare));
        (Play.IsWaiting, Play.ShowsSummary).ShouldBe((false, true));
    }

    [Fact]
    public async Task The_gap_click_silences_the_bars_ahead_and_compares_the_drift()
    {
        // #44: 2 bars on, 2 off. The groove at 96 BPM: a bar is 2.5 s.
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        Open();
        Run("play.gapClick");
        Play.GapText.ShouldBe("2 on · 2 off");
        await StartAsync();
        var bars = Play.Audio.GapSilentBars!;
        bars.ShouldAllBe(b => !b); // decided one bar ahead
        void Enter(int bar) => Play.GapBarEntered(bar, Play.Timeline!.Measures[bar].StartTick + 10); // as the frames report it
        Enter(0);
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat)); // clicked bar, 5 ms early
        Enter(1);
        bars[2].ShouldBeTrue();
        Enter(2);
        bars[3].ShouldBeTrue();
        Play.Feedback.Hit(5010, new Midi.MappedPad(DrumInstrument.HiHat)); // silent bar, 10 ms late
        (Play.Feedback.Perfect, Play.GapStatusText).ShouldBe((2, "silent +10 ms, dragging · clicked −5 ms, rushing"));
        Enter(3);
        bars[4].ShouldBeFalse();

        Run("play.toggle");
        await Eventually.True(() => Play.ShowsSummary);
        Play.Summary!.GapText.ShouldBe("Clicked bars: −5 ms, rushing · silent bars: +10 ms, dragging");
        Play.Audio.GapSilentBars.ShouldBeNull(); // not in the editor's playback

        Play.SetGapModeCommand.Execute(Core.Practice.GapClickMode.Beats);
        Play.GapText.ShouldBe("Beats 2 & 4");
        Play.SetGapBeatsCommand.Execute(Core.Practice.GapBeats.One);
        Play.GapText.ShouldBe("Beat 1 only");
        new SettingsStore(Path.Combine(_dir, "settings.json")).Load().GapClick.Beats.ShouldBe(Core.Practice.GapBeats.One);
    }

    [Fact]
    public void Scroll_mode_is_saved_and_shows_the_sections_as_a_timeline_with_the_next_one()
    {
        // #45, mockup 02
        OpenWithSections();
        Play.IsScrollMode.ShouldBeFalse();
        Run("play.scrollMode");
        Play.IsScrollMode.ShouldBeTrue();
        new SettingsStore(Path.Combine(_dir, "settings.json")).Load().PlayScroll.ShouldBeTrue();
        Play.Segments.Select(s => (s.Label, s.Bars, s.Colour)).ShouldBe([("Groove", 4, 0), ("Fill", 2, 1)]); // the repeat is groove too
        Play.ShowsTimeline.ShouldBeTrue();

        void At(int bar) => Play.UpdateFrame(new PlaybackPosition(Play.Timeline!.Measures[bar].StartTick), playing: false);
        At(1);
        (Play.CurrentSectionText, Play.NextSectionText).ShouldBe(("Groove", "Next: Fill in 3 bars"));
        At(3);
        Play.NextSectionText.ShouldBe("Next: Fill in 1 bar");
        At(4);
        (Play.CurrentSectionText, Play.NextSectionText).ShouldBe(("Fill", ""));

        Play.SetScrollSpeedCommand.Execute(ScrollSpeed.Wide);
        Play.ScrollZoom.ShouldBe(1.3);
        Run("play.scrollMode");
        (Play.IsPageMode, Play.ScrollZoom, Play.ShowsTimeline).ShouldBe((true, 1.0, false));
    }

    [Fact]
    public async Task A_technique_loops_in_practice_until_stopped_and_shows_its_tempo_progress()
    {
        // Owner feedback on #56: one bar and then the summary is no practice; Practice is just practice (Perform decides completion).
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(1, 96, new PassRule(Runs: 2)));
        await StartAsync();
        Play.Audio.IsLooping.ShouldBeTrue(); // the whole exercise, round after round
        (Play.Loop, Play.LoopText).ShouldBe((null, "⟲ Whole exercise")); // no loop of the player's
        (Play.TempoProgress.Left, Play.TempoProgress.Right, Play.TempoProgress.Share).ShouldBe(("not started", "goal 96", 0));
        for (var i = 0; i < 5; i++)
            Play.RoundCompleted(Round(clean: true)); // the first step of the progression: 60 passed
        (Play.TempoProgress.Left, Play.TempoProgress.Share).ShouldBe(("best 60", 0.625));
        Play.IsPlaying.ShouldBeTrue(); // and it goes on until stopped
        Play.PerformBpm.ShouldBe(96); // the goal shown is the tempo Perform plays at
        Run("play.toggle");
        await Eventually.True(() => !Play.IsPlaying);

        Run("play.mode"); // Perform: a fixed number of rounds, then the grade
        await StartAsync();
        (Play.Audio.IsLooping, Play.LoopRoundText).ShouldBe((true, "Round 1 of 2")); // six bars, a pass rule of 2 runs
        Run("play.back");

        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Song", LibraryItemType.Song);
        await StartAsync();
        Play.Audio.IsLooping.ShouldBeFalse(); // a song plays to its end
        Run("play.toggle");
    }

    [Fact]
    public async Task Perform_of_a_technique_plays_its_rounds_back_to_back_and_grades_them_together()
    {
        // Owner feedback on #56: Perform from the courses did not loop; one bar decided the unlock.
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var song = new Song { Metadata = new SongMetadata("one"), Measures = [new Measure { Notes = [new Note(0, DrumInstrument.Snare)] }] };
        _main.OpenPlay(song, "One", LibraryItemType.Technique, new PlayItem(1, 100));
        Run("play.mode");
        Play.PerformRounds.ShouldBe(PlayPageViewModel.PerformMinBars); // one bar: 8 rounds (more than the 3 runs of the pass rule)
        await StartAsync();
        (Play.Audio.IsLooping, Play.LoopRoundText).ShouldBe((true, "Round 1 of 8"));
        for (var round = 1; round < 7; round++)
        {
            Play.RoundCompleted(Round(clean: true)); // judged just before the jump back: still round 1…7
            Play.RoundStarted(round);
        }
        (Play.Audio.IsLooping, Play.LoopRoundText).ShouldBe((true, "Round 7 of 8"));
        Play.RoundCompleted(Round(clean: true));
        (Play.Audio.IsLooping, Play.LoopRoundText).ShouldBe((true, "Round 7 of 8")); // round 7 judged, but not over yet
        Play.RoundStarted(7);
        (Play.Audio.IsLooping, Play.LoopRoundText).ShouldBe((false, "Round 8 of 8")); // the last round: the run ends after it

        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Groove", LibraryItemType.Technique, new PlayItem(2, 100));
        Run("play.mode");
        Play.PerformRounds.ShouldBe(3); // six played bars: the pass rule's 3 runs
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Song", LibraryItemType.Song);
        Run("play.mode");
        Play.PerformRounds.ShouldBe(1); // a song performs once
    }

    [Fact]
    public async Task A_run_is_stored_with_its_hits_and_shows_in_the_library()
    {
        // #57: the run with its settings and every judged note and wrong hit; the library row says it was practised today.
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var library = _main.LibraryService;
        var id = await library.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        var entry = (await library.FindAsync(id))!;
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Rock Groove with Fill", LibraryItemType.Song, PlayItem.From(entry));
        await StartAsync();
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat), 90, midiNote: 42); // the first hi-hat, 5 ms early
        Play.Feedback.Hit(2510, new Midi.MappedPad(DrumInstrument.Crash1), 100, midiNote: 49); // bar 2: no crash there
        Run("play.toggle"); // stop
        await Eventually.True(() => Play.ShowsSummary);

        var run = (await Eventually.Value(async () => (await library.RunsAsync(id)).SingleOrDefault()))!;
        (run.Title, run.Mode, run.Bpm, run.Difficulty, run.Completed, run.FromBar).ShouldBe(("Rock Groove with Fill", RunMode.Practice, 96, "Normal", false, 0));
        (run.Perfect, run.Wrong).ShouldBe((1, 1));
        run.Settings.ShouldContain("\"PerfectMs\":40");
        var hits = await library.HitsAsync(run.Id);
        var perfect = hits.Single(h => h.Rating == Rating.Perfect);
        (perfect.Expected, perfect.Played, perfect.MidiNote, perfect.Velocity, perfect.HiHatOpen, perfect.Bar, perfect.Tick).ShouldBe(
            (DrumInstrument.HiHat, DrumInstrument.HiHat, 42, 90, false, 0, 0.0));
        perfect.OffsetMs!.Value.ShouldBe(-5, 0.5);
        var wrong = hits.Single(h => h.Rating == Rating.Wrong);
        (wrong.Expected, wrong.Played, wrong.Bar).ShouldBe((null, DrumInstrument.Crash1, 1));
        (await library.SessionsAsync()).Single().Day.ShouldBe(DateOnly.FromDateTime(DateTime.Now));

        await _main.Library.RefreshAsync();
        var row = _main.Library.Items.Single(r => r.Id == id);
        (row.LastPractised, row.Entry.Practice!.Days).ShouldBe(("today", 1));
    }

    [Fact]
    public async Task Every_run_with_hits_counts_however_it_ends()
    {
        // Practice time (owner feedback on #57/#61): Esc while playing, Perform stopped without a grade, the score hidden.
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var library = _main.LibraryService;
        var id = await library.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Rock Groove with Fill", LibraryItemType.Song, PlayItem.From((await library.FindAsync(id))!));

        await StartAsync();
        Play.LiveRun.ShouldBeNull(); // nothing hit yet: just listening does not count
        Play.Feedback.Hit(0, new Midi.MappedPad(DrumInstrument.HiHat));
        Play.LiveRun!.Value.ItemId.ShouldBe(id);
        Run("play.back"); // Esc: stops at once, no summary
        await Eventually.True(() => !Play.IsPlaying);
        Play.ShowsSummary.ShouldBeFalse();
        var practice = (await Eventually.Value(async () => (await library.RunsAsync(id)).SingleOrDefault()))!;
        (practice.Mode, practice.Completed, practice.Perfect).ShouldBe((RunMode.Practice, false, 1));
        Play.LiveRun.ShouldBeNull(); // stored: no longer live

        Play.PerformCommand.Execute(null);
        await StartAsync();
        Play.Feedback.Hit(0, new Midi.MappedPad(DrumInstrument.HiHat));
        Run("play.restart"); // Home: the Perform run ends without a grade
        await Eventually.True(() => (library.RunsAsync(id).Result).Count == 2);
        var perform = (await library.RunsAsync(id))[1];
        (perform.Mode, perform.Grade).ShouldBe((RunMode.Perform, (Core.Judging.PerformGrade?)null));

        Play.PracticeCommand.Execute(null);
        Run("play.scoring"); // feedback only
        await StartAsync();
        Play.Feedback.Hit(0, new Midi.MappedPad(DrumInstrument.HiHat));
        Run("play.toggle");
        await Eventually.True(() => (library.RunsAsync(id).Result).Count == 3);
        Play.ShowsSummary.ShouldBeFalse();
    }

    [Fact]
    public async Task A_tap_on_Space_pauses_a_practice_run_and_a_hold_or_Finish_ends_it_with_its_summary()
    {
        // #152
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var library = _main.LibraryService;
        var id = await library.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Rock Groove with Fill", LibraryItemType.Song, PlayItem.From((await library.FindAsync(id))!));
        Play.StopHoldTime = TimeSpan.FromMilliseconds(60);
        Play.CanFinish.ShouldBeFalse();
        await StartAsync();
        (Play.CanFinish, Play.ShowsPause, Play.ShowsStop).ShouldBe((true, true, false));
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat)); // bar 1: perfect

        Run("play.toggle"); // a tap: pauses at once
        Play.ReleaseHold();
        await Eventually.True(() => Play.IsPaused);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        (Play.ShowsSummary, Play.CanFinish).ShouldBe((false, true)); // paused, not finished
        (await library.RunsAsync(id)).ShouldBeEmpty();

        Run("play.nextBar"); // goes on from bar 2: bar 1 stays as played
        Run("play.toggle"); // a tap goes on with the same run
        Play.IsHolding.ShouldBeTrue();
        Play.ReleaseHold();
        await Eventually.True(() => Play.IsPlaying);
        Play.IsPaused.ShouldBeFalse();
        Play.Feedback.RunTally.Perfect.ShouldBe(1);

        Run("play.toggle"); // held: pauses, then finishes
        await Eventually.True(() => Play.ShowsSummary);
        (Play.IsPaused, Play.CanFinish).ShouldBe((false, false));
        Play.Summary!.Perfect.ShouldBe(1);
        var run = (await Eventually.Value(async () => (await library.RunsAsync(id)).SingleOrDefault()))!;
        (run.Perfect, run.Completed).ShouldBe((1, false));
        Play.ReleaseHold();

        // The Finish button while paused; a paused run left with Esc is stored without a summary.
        Play.Summary = null;
        Run("play.restart"); // from bar 1 again
        await StartAsync();
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat));
        Play.PlayStopCommand.Execute(null); // the round button pauses
        await Eventually.True(() => Play.IsPaused);
        Play.FinishCommand.Execute(null);
        Play.ShowsSummary.ShouldBeTrue();
        await Eventually.True(() => library.RunsAsync(id).Result.Count == 2);

        Play.Summary = null;
        Run("play.restart");
        await StartAsync();
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat));
        Play.PlayStopCommand.Execute(null);
        await Eventually.True(() => Play.IsPaused);
        Run("play.back"); // Esc
        Play.IsPaused.ShouldBeFalse();
        Play.ShowsSummary.ShouldBeFalse();
        await Eventually.True(() => library.RunsAsync(id).Result.Count == 3);

        // A hold that ends before the pause has taken effect (the transport stops asynchronously) still finishes the run.
        Play.StopHoldTime = TimeSpan.FromMilliseconds(1);
        Run("play.restart");
        await StartAsync();
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat));
        Run("play.toggle"); // held
        await Eventually.True(() => Play.ShowsSummary, "the hold did not finish the run");
        Play.IsPaused.ShouldBeFalse();
        Play.ReleaseHold();
    }

    [Fact]
    public async Task A_run_left_with_Esc_counts_for_today_on_this_item()
    {
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        Open();
        await StartAsync();
        Play.Feedback.Hit(0, new Midi.MappedPad(DrumInstrument.HiHat)); // perfect
        Run("play.back"); // Esc: no summary
        await Eventually.True(() => !Play.IsPlaying);

        await StartAsync();
        Play.Feedback.Hit(-5, new Midi.MappedPad(DrumInstrument.HiHat));
        Run("play.toggle");
        await Eventually.True(() => Play.ShowsSummary);
        Play.Summary!.TodayText.ShouldStartWith("Runs: 2 ·");
    }

    [Fact]
    public async Task The_editor_shows_and_uses_the_songs_mix()
    {
        // #159: one mix per song, shown in the editor too. #209: except the notated drums: muted where you practise, they still play
        // in the editor, whose mute is its own.
        var id = await _main.LibraryService.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        await _main.Library.RefreshAsync();
        _main.OpenPlay(SampleSongs.RockGrooveWithFill(), "Song", LibraryItemType.Song, PlayItem.From((await _main.LibraryService.FindAsync(id))!));
        Play.Mixer.Strips[1].IsMuted = true; // the drums, in the song's mix
        _main.ClosePlay();

        await _main.Editor.OpenAsync(id);
        _main.Navigate(3);
        var editor = _main.Editor.Mixer!;
        editor.IsSongMix.ShouldBeTrue();
        editor.Strips[1].IsMuted.ShouldBeFalse(); // the editor plays the notated drums
        Play.Audio.Mix!.Drums.Muted.ShouldBeTrue(); // the song's mix (the play view's) keeps them muted
        editor.Strips[1].IsMuted = true; // the editor's own mute
        Play.Audio.OtherDrumsMuted.ShouldBeTrue();
        Play.Audio.DrumsMuted.ShouldBeTrue(); // heard in the editor as its strip shows
        editor.Strips[1].IsMuted = false;
        Play.Audio.Mix!.Drums.Muted.ShouldBeTrue(); // not the song's mix

        _main.Navigate(1); // outside the editor: the default volumes
        Play.Audio.Mix.ShouldBeNull();
        _main.Navigate(3);
        Play.Audio.Mix!.Drums.Muted.ShouldBeTrue();

        await _main.Editor.OpenAsync(null); // a new exercise is not stored: the default volumes
        Play.Audio.Mix.ShouldBeNull();
        _main.Settings.Playback.DrumsEnabled.ShouldBeFalse(); // #209: the default, untouched by the mixes
    }

    [Fact]
    public async Task An_imported_song_brings_its_band_into_the_mixer()
    {
        // #62: the piano of the stored file plays along; mute and solo per instrument.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Drumpilot.slnx")))
            root = root.Parent!;
        var data = File.ReadAllBytes(Path.Combine(root.FullName, "testdata", "public", "import", "drums-and-piano.musicxml"));
        var song = new Song { Metadata = new SongMetadata("Drums and piano"), Measures = [SampleSongs.Groove(), SampleSongs.Groove()] };
        var id = await _main.LibraryService.AddImportedAsync(song, LibraryItemType.Song, new ImportSource("drums-and-piano.musicxml", "musicxml", data, "h"));
        _main.OpenPlay(song, "Drums and piano", LibraryItemType.Song, PlayItem.From((await _main.LibraryService.FindAsync(id))!));
        await Eventually.True(() => Play.Audio.Arrangement is not null && Play.Mixer.Strips.Count == 4);
        Play.Mixer.Strips.Select(s => s.Name).ShouldBe(["Metronome", "Drums", "Band", "Piano"]);
        var piano = Play.Mixer.Strips[3];
        (piano.HasVolume, piano.CanSolo).ShouldBe((true, true));
        piano.IsSolo = true;
        Play.Audio.IsTrackSolo(0).ShouldBeTrue();

        // #66: a library song keeps its own mix; the default volumes of the settings stay as they are.
        Play.Mixer.IsSongMix.ShouldBeTrue();
        piano.Volume = 40;
        Play.Mixer.Strips[1].IsMuted = true;
        Play.Mixer.Strips[0].Volume = 55;
        Play.Audio.TrackVolume(0).ShouldBe(0.4);
        _main.Settings.Playback.DrumsEnabled.ShouldBeFalse(); // #209: the default (off), untouched by the song's mix
        SongMix? saved = null;
        for (var i = 0; i < 100 && saved?.Track(0).Volume != 0.4; i++) // saved after a moment
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            saved = (await _main.LibraryService.FindAsync(id))!.Mix;
        }
        saved.ShouldNotBeNull().Track(0).Volume.ShouldBe(0.4);
        (saved.Drums.Muted, saved.Metronome.Volume).ShouldBe((true, 0.55));

        _main.ClosePlay();
        _main.OpenPlay(song, "Not stored", LibraryItemType.Song); // e.g. the import preview: no band, the default volumes
        await Eventually.True(() => Play.Audio.Arrangement is null);
        Play.Mixer.Strips.Count.ShouldBe(2);
        Play.Mixer.IsSongMix.ShouldBeFalse();
        Play.Mixer.Strips[1].IsMuted.ShouldBeTrue(); // #209: where you practise, the notated drums are off by default
        Play.Mixer.Strips[0].Volume.ShouldBe(_main.Settings.Playback.MetronomeVolume);

        _main.ClosePlay();
        _main.OpenPlay(song, "Drums and piano", LibraryItemType.Song, PlayItem.From((await _main.LibraryService.FindAsync(id))!));
        await Eventually.True(() => Play.Mixer.Strips.Count == 4);
        (Play.Mixer.Strips[0].Volume, Play.Mixer.Strips[1].IsMuted, Play.Mixer.Strips[3].Volume, Play.Mixer.Strips[3].IsSolo).ShouldBe((55.0, true, 40.0, false));
        Play.Mixer.ResetCommand.Execute(null);
        (Play.Mixer.Strips[1].IsMuted, Play.Mixer.Strips[3].Volume).ShouldBe((true, 100.0)); // the defaults: the notated drums off (#209)
    }

    [Fact]
    public async Task The_drumless_intro_plays_before_the_song_with_its_backing_track()
    {
        // #142: the stored song kept only the last bar of the file; the intro brings the first one back, empty, and the alignment
        // moves with it, so the song stays where it was in the recording.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Drumpilot.slnx")))
            root = root.Parent!;
        var data = File.ReadAllBytes(Path.Combine(root.FullName, "testdata", "public", "import", "drums-and-piano.musicxml"));
        var song = new Song { Metadata = new SongMetadata("Drums and piano"), Measures = [SampleSongs.Groove()] };
        var library = _main.LibraryService;
        var id = await library.AddImportedAsync(song, LibraryItemType.Song, new ImportSource("drums-and-piano.musicxml", "musicxml", data, "h"));
        var recording = Path.Combine(_dir, "take.mp3");
        await File.WriteAllBytesAsync(recording, [1, 2, 3], TestContext.Current.CancellationToken);
        (await library.AttachBackingAsync(id, recording)).ShouldBeTrue();
        // #144: a recording of the whole song starts with the file's bar 1: without the intro the song starts after it.
        var fileIntroMs = (await library.FindAsync(id))!.Backing!.OffsetMs;
        fileIntroMs.ShouldBeGreaterThan(0);
        (await library.SetBackingAlignmentAsync(id, 5000, [new BackingAnchor(0, 5000)])).ShouldBeTrue();

        (await library.SetIntroAsync(id, true)).ShouldBe(1);
        var backing = (await library.FindAsync(id))!.Backing!;
        var intro = backing.Intro.ShouldNotBeNull();
        intro.Measures.ShouldHaveSingleItem().Notes.ShouldBeEmpty();
        var (_, introMs) = SongIntro.Length(intro);
        backing.OffsetMs.ShouldBe(5000 - introMs, 0.001);
        backing.Anchors.ShouldBe([new BackingAnchor(1, 5000)]); // the same bar of the song, now the second
        (await library.SetIntroAsync(id, true)).ShouldBe(1); // already on

        await Eventually.True(() => _main.Library.Entry(id)?.Backing?.Intro is not null);
        _main.OpenPlay((await library.LoadAsync(id))!, "Drums and piano", LibraryItemType.Song, PlayItem.From(_main.Library.Entry(id)!));
        Play.Song!.Measures.Count.ShouldBe(2);
        Play.Song!.Measures[0].Notes.ShouldBeEmpty();
        _main.ClosePlay();

        (await library.SetIntroAsync(id, false)).ShouldBe(0);
        backing = (await library.FindAsync(id))!.Backing!;
        (backing.Intro, backing.OffsetMs).ShouldBe((null, 5000.0));
        backing.Anchors.ShouldBe([new BackingAnchor(0, 5000)]);

        // Not aligned yet: the intro starts with the recording.
        (await library.SetBackingAlignmentAsync(id, 0, [])).ShouldBeTrue();
        (await library.SetIntroAsync(id, true)).ShouldBe(1);
        (await library.FindAsync(id))!.Backing!.OffsetMs.ShouldBe(0);
        (await library.SetIntroAsync(id, false)).ShouldBe(0); // #144: the intro began at 0:00, so the song starts after it
        (await library.FindAsync(id))!.Backing!.OffsetMs.ShouldBe(fileIntroMs, 0.001);

        // #146: an older start without pins (the song at 0.3 s, from before the intro) puts bar 1 at 0:00, never before the recording.
        (await library.SetBackingAlignmentAsync(id, 300, [])).ShouldBeTrue();
        (await library.SetIntroAsync(id, true)).ShouldBe(1);
        (await library.FindAsync(id))!.Backing!.OffsetMs.ShouldBe(0);

        // #180: the intro does not need a recording: it stays when the recording goes, plays without it and switches without it.
        await library.RemoveBackingAsync(id);
        (await library.FindAsync(id))!.Intro.ShouldNotBeNull();
        await Eventually.True(() => _main.Library.Entry(id) is { Backing: null, Intro: not null });
        _main.Library.Selected = _main.Library.Items.Single(r => r.Id == id);
        (_main.Library.HasIntroOption, _main.Library.PlayIntro).ShouldBe((true, true));
        _main.OpenPlay((await library.LoadAsync(id))!, "Drums and piano", LibraryItemType.Song, PlayItem.From(_main.Library.Entry(id)!));
        Play.Song!.Measures.Count.ShouldBe(2);
        _main.ClosePlay();
        (await library.SetIntroAsync(id, false)).ShouldBe(0);
        (await library.FindAsync(id))!.Intro.ShouldBeNull();
        (await library.SetIntroAsync(id, true)).ShouldBe(1);
        (await library.FindAsync(id))!.Intro.ShouldNotBeNull();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_alignment_page_mixes_the_drums_and_the_recording_in_the_songs_mix()
    {
        // #147: turning the recording down while aligning is the song's own mix, so the play view has it too; outside it the defaults.
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var wav = Path.Combine(_dir, "take.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(wav, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            writer.WriteSamples(new float[2 * 48000], 0, 2 * 48000);
        var library = _main.LibraryService;
        var id = await library.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        (await library.AttachBackingAsync(id, wav)).ShouldBeTrue();
        await Eventually.True(() => _main.Library.Entry(id)?.Backing is not null);

        await _main.Library.OpenAlign!(id);
        _main.IsAlignOpen.ShouldBeTrue();
        var mixer = _main.Align.Mixer.ShouldNotBeNull();
        mixer.IsSongMix.ShouldBeTrue();
        await Eventually.True(() => mixer.Strips.Any(s => s.Name == "Backing"), "no strip for the recording");
        mixer.Strips.Select(s => s.Name).ShouldBe(["Metronome", "Drums", "Backing"]);
        mixer.Strips[2].Volume = 30;
        mixer.Strips[1].Volume = 100;
        _main.Play.Audio.Mix!.Backing.Volume.ShouldBe(0.3);

        SongMix? saved = null;
        for (var i = 0; i < 100 && saved?.Backing.Volume != 0.3; i++) // saved after a moment
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            saved = (await library.FindAsync(id))!.Mix;
        }
        (saved.ShouldNotBeNull().Backing.Volume, saved.Drums.Volume).ShouldBe((0.3, 1.0));

        _main.Align.CancelCommand.Execute(null);
        _main.IsAlignOpen.ShouldBeFalse();
        _main.Play.Audio.Mix.ShouldBeNull();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_alignment_page_auto_aligns_from_the_recording()
    {
        // #180: a recording of the song's drums that starts 2 s in: "Auto-align" pins the first bar there, marked as suggested
        // until it is moved by hand; nothing is saved before "Save alignment".
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        var song = new Song { Metadata = new SongMetadata("Groove"), InitialTempoBpm = 120, Measures = [.. Enumerable.Repeat(SampleSongs.Groove(), 16)] };
        var samples = new float[2 * 48000 * 36];
        var random = new Random(180);
        foreach (var note in new Timeline(song).Notes().Where(n => n.Note.Instrument is DrumInstrument.Kick or DrumInstrument.Snare))
        {
            var start = (int)((2 + note.Seconds) * 48000);
            for (var k = 0; k < 480; k++)
                samples[2 * (start + k)] = samples[2 * (start + k) + 1] = (float)(0.8 * Math.Exp(-k / 120.0) * (random.NextDouble() - 0.5));
        }
        var wav = Path.Combine(_dir, "take.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(wav, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)))
            writer.WriteSamples(samples, 0, samples.Length);
        var library = _main.LibraryService;
        var id = await library.AddAsync(song, LibraryItemType.Song);
        (await library.AttachBackingAsync(id, wav)).ShouldBeTrue();
        await Eventually.True(() => _main.Library.Entry(id)?.Backing is not null);

        await _main.Library.OpenAlign!(id);
        var align = _main.Align;
        align.Track.ShouldNotBeNull();
        await align.AutoAlignCommand.ExecuteAsync(null);
        var pin = align.Anchors.ShouldHaveSingleItem();
        (pin.Bar, pin.Suggested).ShouldBe((0, true));
        pin.AudioMs.ShouldBe(2000, 10);
        pin.Text.ShouldEndWith("· suggested");
        align.SuggestText.ShouldBe("The recording keeps the tab's tempo throughout: one pin is enough.");
        align.Speed.ShouldBe(1);
        (await library.FindAsync(id))!.Backing!.Anchors.ShouldBeEmpty(); // not saved yet

        align.SelectedAnchor = pin;
        align.NudgeBy(10);
        align.Anchors.Single().Suggested.ShouldBeFalse(); // moved by hand: the owner's pin
        await align.SaveCommand.ExecuteAsync(null);
        (await library.FindAsync(id))!.Backing!.Anchors.ShouldHaveSingleItem().AudioMs.ShouldBe(pin.AudioMs + 10, 0.1);
    }

    [Theory]
    [InlineData(80, 70)]
    [InlineData(96, 85)]
    [InlineData(120, 105)]
    [InlineData(22, 20)]
    public void A_worst_bar_is_practised_at_seven_eighths_of_the_tempo(int bpm, int slower) =>
        PlayPageViewModel.WorstBarBpm(bpm).ShouldBe(slower);

    [Fact]
    public async Task Practising_a_worst_bar_loops_it_slower_and_starts()
    {
        // #59: from a Perform run's summary: back to Practice, the fill (written bar 3, played 5th after the repeat) looped at 85 BPM.
        new SettingsStore(Path.Combine(_dir, "settings.json")).Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        Open();
        Play.PerformCommand.Execute(null);
        Play.IsPerform.ShouldBeTrue();
        Play.PractiseBar(2);
        Play.IsPerform.ShouldBeFalse();
        Play.Loop.ShouldBe(new PlayLoop(4, 4, null));
        Play.Bpm.ShouldBe(85);
        await Eventually.True(() => Play.IsPlaying, "the loop did not start");
        Run("play.toggle");
    }

    private async Task StartAsync()
    {
        Play.PlayStopCommand.Execute(null);
        await Eventually.True(() => Play.IsPlaying, "playback did not start");
    }
}
