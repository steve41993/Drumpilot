using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.Audio.Tests;

/// <summary>#180: suggested pins from the song's drum hits in the recording.</summary>
public sealed class AlignmentAnalysisTests
{
    private const int Rate = 22050;

    // 24 bars (or `bars`) of a rock groove at 120 BPM (2 s a bar): kick on 1 and 3 (and the "and" of 3), snare on 2 and 4, fills now and then.
    private static Song Groove(int bars = 24)
    {
        Measure Bar(int i) => new()
        {
            Notes = [
                new Note(0, DrumInstrument.Kick), new Note(960, DrumInstrument.Snare), new Note(1920, DrumInstrument.Kick),
                new Note(2400, DrumInstrument.Kick), new Note(2880, DrumInstrument.Snare),
                // A fill now and then, a different one each time (a song does not repeat itself exactly).
                .. i % 4 == 3 ? Enumerable.Range(0, 1 + i % 3).Select(k => new Note(3600 - 240 * k, k % 2 == 0 ? DrumInstrument.FloorTom : DrumInstrument.Tom1)) : [],
                .. i % 5 == 2 ? new[] { new Note(1680, DrumInstrument.Snare) } : [],
            ],
        };
        return new Song { Metadata = new SongMetadata("Groove"), InitialTempoBpm = 120, Measures = [.. Enumerable.Range(0, bars).Select(Bar)] };
    }

    // A recording of the song: a short burst at every drum hit, at the audio time `at` gives for the song time, over quiet noise.
    private static float[] Recording(Timeline timeline, Func<double, double> at, double seconds)
    {
        var random = new Random(180);
        var samples = new float[2 * (int)(seconds * Rate)];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (float)(0.01 * (random.NextDouble() - 0.5));
        foreach (var note in timeline.Notes())
        {
            var start = (int)Math.Round(at(note.Seconds) * Rate);
            for (var k = 0; k < Rate / 100 && start + k < samples.Length / 2; k++)
            {
                var value = (float)(0.8 * Math.Exp(-k / (Rate / 400.0)) * (random.NextDouble() - 0.5));
                samples[2 * (start + k)] += value;
                samples[2 * (start + k) + 1] += value;
            }
        }
        return samples;
    }

    [Fact]
    public void A_recording_at_the_notated_tempo_needs_one_pin()
    {
        var song = Groove();
        var timeline = new Timeline(song);
        var result = AlignmentAnalysis.Suggest(timeline, song, Recording(timeline, t => 1.3 + t, 52), Rate, cancel: TestContext.Current.CancellationToken);
        var pin = result.Pins.ShouldHaveSingleItem();
        pin.Bar.ShouldBe(0);
        pin.AudioMs.ShouldBe(1300, 10);
        result.Bars.ShouldNotContain(b => b.Poor);
    }

    [Fact]
    public void A_drift_gets_a_pin_where_it_starts_and_where_it_is_steady_again()
    {
        // Bars 9–12 (from 16 s to 24 s) are played faster: the recording is 0.2 s ahead from bar 13 on, like the verses of "Black Mammoth".
        var song = Groove();
        var timeline = new Timeline(song);
        double At(double t) => t < 16 ? 1 + t : t < 24 ? 1 + t - 0.2 * (t - 16) / 8 : 0.8 + t;
        var result = AlignmentAnalysis.Suggest(timeline, song, Recording(timeline, At, 52), Rate, cancel: TestContext.Current.CancellationToken);

        result.Stretches.Count.ShouldBe(2);
        result.Pins.Count.ShouldBe(3);
        result.Pins[0].Bar.ShouldBe(0);
        result.Pins[1].Bar.ShouldBeInRange(7, 9); // where the drift starts
        result.Pins[2].Bar.ShouldBeInRange(11, 13); // where it is steady again
        foreach (var pin in result.Pins)
            pin.AudioMs.ShouldBe(1000 * At(2.0 * pin.Bar), 10, $"bar {pin.Bar + 1}");

        // Pinned, the song plays in time with the recording at every hit; around the drift, where the pins stretch it evenly, closely.
        var aligned = BackingAlignment.Of(timeline, result.Pins);
        foreach (var note in timeline.Notes())
            aligned.AudioMsAt(note.Tick, timeline.TempoMap).ShouldBe(1000 * At(note.Seconds), note.Seconds is > 13 and < 26 ? 50 : 15, $"the hit at {note.Seconds} s");
    }

    [Fact]
    public void A_song_may_start_minutes_into_the_recording_and_end_after_it()
    {
        // "Puppe": the tab starts at 1:14 of the recording. Here the recording ends in bar 23, before the song.
        var song = Groove();
        var timeline = new Timeline(song);
        var result = AlignmentAnalysis.Suggest(timeline, song, Recording(timeline, t => 30 + t, 75), Rate, cancel: TestContext.Current.CancellationToken);
        result.Pins.ShouldHaveSingleItem().AudioMs.ShouldBe(30_000, 10);
        result.Bars.Max(b => b.Bar).ShouldBeLessThan(23);
    }

    [Fact]
    public void An_early_drift_does_not_move_the_start_to_a_later_passage()
    {
        // "Too Late" (#180): the recording drifts early, and later on the opening comes back exactly in time. The first bars alone
        // fit the reprise better, but from there the song runs past the recording's end: the start is where the whole song fits.
        var song = Groove();
        var timeline = new Timeline(song);
        double At(double t) => t < 8 ? 1 + t : t < 16 ? 1 + t + 0.4 * (t - 8) / 8 : 1.4 + t; // 100 ms a bar, faster than "Too Late"
        var once = Recording(timeline, At, 52);
        var reprise = Recording(timeline, t => t, 24); // the first 12 bars again, in time
        var recording = new float[once.Length + reprise.Length];
        once.CopyTo(recording, 0);
        reprise.CopyTo(recording, once.Length);
        var result = AlignmentAnalysis.Suggest(timeline, song, recording, Rate, toleranceMs: 10, cancel: TestContext.Current.CancellationToken);
        result.Pins[0].Bar.ShouldBe(0);
        result.Pins[0].AudioMs.ShouldBe(1000, 10);
        // And the song follows the drift with a tolerance of 10 ms (Settings), every hit within 35 ms although it moves 100 ms a bar
        // here (a bar is measured as a whole, so inside a fast drift its downbeat is an estimate).
        var aligned = BackingAlignment.Of(timeline, result.Pins);
        foreach (var note in timeline.Notes())
            aligned.AudioMsAt(note.Tick, timeline.TempoMap).ShouldBe(1000 * At(note.Seconds), 35, $"the hit at {note.Seconds} s");
    }

    [Fact]
    public void A_buried_opening_does_not_move_the_start_into_the_groove_that_repeats()
    {
        // "Spring" (#228): in the recording's drums the first 16 bars are buried under other onsets (what is left of the band), and
        // the groove repeats through the song. The first 32 bars alone fit best 16 bars later, where every bar is clear, and all
        // their best places lie in that later passage; from there the song runs past the recording's end. Only the true start
        // lines up the whole song.
        var song = Groove(48);
        var timeline = new Timeline(song);
        var recording = Recording(timeline, t => 5 + t, 102);
        var random = new Random(228);
        for (var at = 5.0; at < 37; at += 0.05 + 0.1 * random.NextDouble()) // about ten onsets a second, off the beat
        {
            var start = (int)Math.Round(at * Rate);
            for (var k = 0; k < Rate / 100; k++)
            {
                var value = (float)(0.8 * Math.Exp(-k / (Rate / 400.0)) * (random.NextDouble() - 0.5));
                recording[2 * (start + k)] += value;
                recording[2 * (start + k) + 1] += value;
            }
        }
        var result = AlignmentAnalysis.Suggest(timeline, song, recording, Rate, cancel: TestContext.Current.CancellationToken);
        result.Pins[0].Bar.ShouldBe(0);
        result.Pins[0].AudioMs.ShouldBe(5000, 10, string.Join(" ", result.Pins));
        result.Bars.Max(b => b.Bar).ShouldBe(47); // the whole song is in the recording
    }

    [Fact]
    public void Sections_do_not_move_the_pins()
    {
        // Owner (#180): a pin on the chorus start, after the drift had ended, spread the drift over steady bars. The pins go where
        // the recording says, whatever the sections.
        double At(double t) => t < 16 ? 1 + t : t < 24 ? 1 + t - 0.2 * (t - 16) / 8 : 0.8 + t;
        var plain = Groove();
        var withSections = plain with { Sections = [new Section("Intro", 0, 5), new Section("Verse", 6, 15), new Section("Chorus", 16, 23)] };
        var pins = new[] { plain, withSections }.Select(song =>
        {
            var timeline = new Timeline(song);
            return AlignmentAnalysis.Suggest(timeline, song, Recording(timeline, At, 52), Rate, cancel: TestContext.Current.CancellationToken).Pins;
        }).ToList();
        pins[1].ShouldBe(pins[0]);
        pins[1].ShouldNotContain(p => p.Bar == 6 || p.Bar == 16);
    }

    [Fact]
    public void An_uneven_drift_gets_more_pins_until_every_bar_is_close()
    {
        // The recording gets 0.15 s ahead in bars 9–10, holds for two bars (too short to count as steady) and gets another 0.15 s
        // ahead in bars 13–14: one even stretch over all of it would be up to 75 ms off, so a pin goes in between.
        var song = Groove();
        var timeline = new Timeline(song);
        double At(double t) => 1 + t - t switch
        {
            < 16 => 0,
            < 20 => 0.15 * (t - 16) / 4,
            < 24 => 0.15,
            < 28 => 0.15 + 0.15 * (t - 24) / 4,
            _ => 0.3,
        };
        var result = AlignmentAnalysis.Suggest(timeline, song, Recording(timeline, At, 52), Rate, cancel: TestContext.Current.CancellationToken);
        result.Pins.Count.ShouldBeGreaterThan(3, string.Join(" ", result.Bars.Select(b => $"{b.Bar}:{b.LagSeconds:0.000}{(b.Poor ? "p" : "")}")) + " / " + string.Join(" ", result.Stretches));
        var aligned = BackingAlignment.Of(timeline, result.Pins);
        foreach (var note in timeline.Notes())
            aligned.AudioMsAt(note.Tick, timeline.TempoMap).ShouldBe(1000 * At(note.Seconds), 35, $"the hit at {note.Seconds} s; pins {string.Join(" ", result.Pins)}; bars {string.Join(" ", result.Bars.Select(b => $"{b.Bar}:{b.LagSeconds:0.000}"))}");
    }
}
