using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.Audio.Tests;

public class MetronomeTests
{
    private const int Rate = 48000;
    private static readonly TimeSignature ThreeFour = new(3, 4);

    private static MetronomeBar[] Bars(params TimeSignature[] signatures)
    {
        var bars = new List<MetronomeBar>();
        long tick = 0;
        foreach (var s in signatures)
        {
            bars.Add(new MetronomeBar(tick, s));
            tick += s.TicksPerMeasure;
        }
        return [.. bars];
    }

    [Fact]
    public void Every_bar_clicks_in_its_own_time_signature()
    {
        var clicks = MetronomeTrack.Build(Bars(TimeSignature.FourFour, ThreeFour), new MetronomeSettings());
        clicks.Select(c => (c.Tick, c.Kind)).ShouldBe(
        [
            (0L, ClickKind.Accent), (960L, ClickKind.Beat), (1920L, ClickKind.Beat), (2880L, ClickKind.Beat),
            (3840L, ClickKind.Accent), (4800L, ClickKind.Beat), (5760L, ClickKind.Beat),
        ]);
        MetronomeTrack.Build(Bars(TimeSignature.FourFour), new MetronomeSettings { Enabled = false }).ShouldBeEmpty();
    }

    [Fact]
    public void Subdivisions_between_the_beats()
    {
        var triplets = MetronomeTrack.Build(Bars(TimeSignature.FourFour), new MetronomeSettings { Subdivision = Subdivision.Triplets });
        triplets.Take(4).Select(c => (c.Tick, c.Kind)).ShouldBe([(0L, ClickKind.Accent), (320L, ClickKind.Subdivision), (640L, ClickKind.Subdivision), (960L, ClickKind.Beat)]);
    }

    [Fact]
    public void The_count_in_uses_the_start_bars_tempo_and_metre()
    {
        // Start bar in 3/4 at 60 bpm, starting at frame 500 000: three beats of 48 000 frames right before it.
        var countIn = MetronomeTrack.BuildCountIn(1, ThreeFour, 60, 500_000, Rate, spoken: false);
        countIn.Clicks.Select(c => (c.Frame, c.Kind, c.Number)).ShouldBe([(356_000L, ClickKind.Accent, 1), (404_000L, ClickKind.Beat, 2), (452_000L, ClickKind.Beat, 3)]);
        countIn.StartFrame.ShouldBe(356_000);
        countIn.EndFrame.ShouldBe(500_000);
        countIn.BeatAt(404_000 + 24_000).ShouldBe((2, 0.5));
        countIn.BeatAt(500_000).ShouldBeNull();

        var spoken = MetronomeTrack.BuildCountIn(2, TimeSignature.FourFour, 120, 0, Rate, spoken: true);
        spoken.Clicks.Select(c => c.Number).ShouldBe([1, 2, 3, 4, 1, 2, 3, 4]);
        spoken.Clicks.ShouldAllBe(c => c.Kind == ClickKind.Spoken);
    }

    [Fact]
    public void Every_click_starts_on_the_exact_frame_and_the_count_in_replaces_the_songs_clicks_under_it()
    {
        var sounds = new MetronomeSounds(Rate, [1f, 0.5f], [0.25f], []);
        // Two bars at 100 bpm (a beat is 28 800 frames); playback starts at bar 2 with a count-in at 120 bpm (24 000 frames a beat).
        var map = new TempoMap(100);
        var countIn = MetronomeTrack.BuildCountIn(1, TimeSignature.FourFour, 120, 4 * 28800, Rate, spoken: false);
        var source = new MetronomeSource
        {
            Program = new MetronomeProgram(MetronomeTrack.Build(Bars(TimeSignature.FourFour, TimeSignature.FourFour), new()), sounds, countIn),
        };
        var output = new List<float>();
        var buffer = new float[2 * 128];
        var from = countIn.StartFrame;
        for (var frame = from; frame < 6 * 28800; frame += 128)
        {
            Array.Clear(buffer);
            source.Mix(buffer, new MixBlock(0, frame, true, 128, Rate, map));
            for (var i = 0; i < buffer.Length; i += 2)
                output.Add(buffer[i]);
        }
        var onsets = output.Select((v, i) => (v, i)).Where(x => x.v != 0 && (x.i == 0 || output[x.i - 1] == 0)).Select(x => x.i + from).ToList();
        // Four count-in beats 24 000 apart (no bar-1 clicks under them), then bar 2 on its own 28 800 grid.
        onsets.ShouldBe([from, from + 24000, from + 48000, from + 72000, 4 * 28800, 5 * 28800]);
        output[(int)(4 * 28800 - from)].ShouldBe(1f); // accent sound at full gain on beat 1
        output[(int)(5 * 28800 - from)].ShouldBe(0.25f * MetronomeProgram.BeatGain);
    }

    [Fact]
    public void Gap_click_silences_whole_bars_or_beats()
    {
        // #44: two bars at 100 bpm (a beat is 28 800 frames).
        var sounds = new MetronomeSounds(Rate, [1f], [1f], []);
        var map = new TempoMap(100);
        List<long> Onsets(MetronomeSource source)
        {
            var output = new List<float>();
            var buffer = new float[2 * 128];
            for (var frame = 0L; frame < 8 * 28800; frame += 128)
            {
                Array.Clear(buffer);
                source.Mix(buffer, new MixBlock(0, frame, true, 128, Rate, map));
                for (var i = 0; i < buffer.Length; i += 2)
                    output.Add(buffer[i]);
            }
            return output.Select((v, i) => (v, i)).Where(x => x.v != 0 && (x.i == 0 || output[x.i - 1] == 0)).Select(x => (long)x.i).ToList();
        }
        var program = new MetronomeProgram(MetronomeTrack.Build(Bars(TimeSignature.FourFour, TimeSignature.FourFour), new()), sounds);

        Onsets(new MetronomeSource { Program = program, SilentBars = [false, true] }).ShouldBe([0, 28800, 2 * 28800, 3 * 28800]);
        Onsets(new MetronomeSource { Program = program, BeatMask = 0b1010 }).ShouldBe([28800, 3 * 28800, 5 * 28800, 7 * 28800]); // 2 and 4
    }

    [Fact]
    public void A_seek_restarts_the_schedule_and_stopping_silences()
    {
        var sounds = new MetronomeSounds(Rate, [1f], [1f], []);
        var source = new MetronomeSource { Program = new MetronomeProgram(MetronomeTrack.Build(Bars(TimeSignature.FourFour, TimeSignature.FourFour), new() { CountInBars = 0 }), sounds) };
        var map = new TempoMap(120); // beat = 24 000 frames
        var buffer = new float[2 * 100];
        source.Mix(buffer, new MixBlock(0, 23950, true, 100, Rate, map));
        buffer[2 * 50].ShouldBe(0.75f); // beat 2 at frame 24 000
        Array.Clear(buffer);
        source.Mix(buffer, new MixBlock(100, 95990, true, 100, Rate, map)); // jumped to just before bar 2
        buffer[2 * 10].ShouldBe(1f);
        Array.Clear(buffer);
        source.Mix(buffer, new MixBlock(200, 24000, false, 100, Rate, map));
        buffer.ShouldAllBe(v => v == 0f);
    }

    [Fact]
    public void Built_in_sounds_are_short_and_normalized()
    {
        foreach (var sound in Enum.GetValues<ClickSound>().Where(s => s != ClickSound.Custom))
        {
            var samples = ClickSounds.Render(sound, Rate);
            samples.Length.ShouldBeInRange(Rate / 50, Rate / 3);
            samples.Max(Math.Abs).ShouldBe(0.8f, 1e-4f);
        }
    }

    [Fact]
    public void Resampling_and_trimming()
    {
        ClickSounds.Resample([0f, 1f, 0f, -1f], 24000, 48000).Length.ShouldBe(8);
        ClickSounds.Trim([0f, 0.001f, 0.5f, 0.2f, 0.001f, 0f]).ShouldBe([0.5f, 0.2f]);
    }
}
