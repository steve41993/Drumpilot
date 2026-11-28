using Drumpilot.App.Dev;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>
/// #91: a scripted run on the silent dev clock. Hits stamped from the engine clock (as <c>simulate_hits</c> does) are judged
/// exactly at their time plus the offset, whatever the real timing of the test machine.
/// </summary>
public sealed class SilentClockTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    public async Task A_scripted_run_gives_the_expected_judgements()
    {
        using var output = new SilentAudioOutput();
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(store.Load() with { Metronome = store.Load().Metronome with { CountInBars = 0 } });
        using var audio = new AudioService(output, store);
        var midi = new MidiService(new FakeMidiInput(), store, new MemoryDeviceStore());
        var feedback = new LiveFeedbackViewModel(audio, midi, a => a());
        // One bar of the groove at 240 BPM: 13 notes in one second; then three empty bars, so the run lasts four seconds and the hits
        // are stamped while the transport still plays, however late this thread gets to run (#125).
        var song = new Song { Metadata = new SongMetadata("t"), InitialTempoBpm = 240, Measures = [SampleSongs.Groove(), new Measure(), new Measure(), new Measure()] };
        var timeline = new Timeline(song);
        var notes = timeline.Notes().ToList();
        double[] offsets = [0, -45, 50, 12, double.NaN]; // NaN = not played
        feedback.Start(song, timeline, timeline.TempoMap, 0);

        // #125: told the moment playback starts (polling it every 5 ms missed a start and end in one burst of the silent clock).
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AudioService.IsPlaying) && audio.IsPlaying)
                started.TrySetResult();
        };
        var play = audio.PlayAsync(song, 0, null);
        // Only a guard against a hang: loading the SoundFont takes longer while all test projects run in parallel.
        var first = await Task.WhenAny(started.Task, play, Task.Delay(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        first.ShouldBe(started.Task, $"playback did not start (ended: {play.IsCompleted}, error: {audio.Error})");
        for (var i = 0; i < notes.Count; i++)
        {
            var offset = offsets[i % offsets.Length];
            if (double.IsNaN(offset))
                continue;
            var at = timeline.TempoMap.ToSeconds(notes[i].Tick) * 1000 + offset;
            var number = MappingProfile.GeneralMidi.Pads.First(p => p.Pad == new MappedPad(notes[i].Note.Instrument)).Notes[0];
            midi.Inject(MidiMessage.NoteOnMessage(number, 100, audio.QpcForHitMs(at, midi.InputLatencyMs)!.Value));
        }
        await play.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        feedback.Advance(double.MaxValue);

        // 13 notes: offsets cycle 0, −45, +50, +12, missed.
        (feedback.Perfect, feedback.Early, feedback.Late, feedback.Missed, feedback.Wrong).ShouldBe((5, 3, 3, 2, 0));
        feedback.Notes.Values.Where(j => j.OffsetMs is not null).ShouldAllBe(j => Math.Abs(j.OffsetMs!.Value - Math.Round(j.OffsetMs.Value)) < 0.5);
        feedback.Notes.Values.Where(j => j.Rating == Core.Judging.Rating.Early).ShouldAllBe(j => Math.Abs(j.OffsetMs!.Value + 45) < 0.5);
    }
}
