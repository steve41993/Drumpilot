using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#64: bars pinned to a recording set the offset and the tempo the song plays.</summary>
public class BackingAlignmentTests
{
    // Eight bars of 4/4 at 120 BPM: two seconds per bar.
    private static readonly Song Song = new()
    {
        Metadata = new SongMetadata("t"),
        InitialTempoBpm = 120,
        Measures = [.. Enumerable.Range(0, 8).Select(_ => new Measure())],
    };

    private static readonly Timeline Notated = new(Song);
    private static long Bar(int bar) => bar * TimeSignature.FourFour.TicksPerMeasure;

    [Fact]
    public void Without_anchors_the_offset_stays_and_one_anchor_only_moves_the_song()
    {
        BackingAlignment.Of(Notated, [], 300).ShouldBe(new AlignmentResult(300, null));
        // Bar 3 (index 2) at 5.5 s in the audio: the song starts 1.5 s into it.
        var moved = BackingAlignment.Of(Notated, [new BackingAnchor(2, 5500)]);
        moved.ShouldBe(new AlignmentResult(1500, null));
        moved.AudioMsAt(Bar(4), Notated.TempoMap).ShouldBe(9500);
    }

    [Fact]
    public void Anchors_make_the_bars_last_as_long_as_in_the_recording()
    {
        // The recording: bar 1 at 1 s, bar 3 at 6 s (slower: 2.5 s per bar), bar 5 at 9 s (faster: 1.5 s per bar).
        var aligned = BackingAlignment.Of(Notated, [new BackingAnchor(0, 1000), new BackingAnchor(2, 6000), new BackingAnchor(4, 9000)]);
        aligned.OffsetMs.ShouldBe(1000, 0.001);
        aligned.Tempo.ShouldNotBeNull();
        aligned.AudioMsAt(Bar(2), Notated.TempoMap).ShouldBe(6000, 0.01);
        aligned.AudioMsAt(Bar(4), Notated.TempoMap).ShouldBe(9000, 0.01);
        aligned.AudioMsAt(Bar(1), Notated.TempoMap).ShouldBe(3500, 0.01); // halfway through the slow stretch
        aligned.AudioMsAt(Bar(6), Notated.TempoMap).ShouldBe(13000, 0.01); // after the last anchor: the song's speed (#139), as written
        (aligned.Tempo.TempoAt(0), aligned.Tempo.TempoAt(Bar(3)), aligned.Tempo.TempoAt(Bar(5))).ShouldBe((96.0, 160.0, 120.0));
    }

    [Fact]
    public void The_timeline_of_a_song_follows_its_recording()
    {
        var aligned = BackingAlignment.Of(Notated, [new BackingAnchor(0, 0), new BackingAnchor(4, 10000)]);
        var timeline = new Timeline(Song with { PlayedTempo = aligned.Tempo });
        timeline.TempoMap.ToSeconds(Bar(4)).ShouldBe(10, 0.001);
        SongSerializer.ToJson(Song with { PlayedTempo = aligned.Tempo }).ShouldBe(SongSerializer.ToJson(Song)); // never stored
    }

    [Fact]
    public void Anchors_out_of_order_or_out_of_the_song_are_left_out()
    {
        var aligned = BackingAlignment.Of(Notated, [new BackingAnchor(0, 1000), new BackingAnchor(3, 500), new BackingAnchor(99, 30000), new BackingAnchor(2, 5000)]);
        aligned.AudioMsAt(Bar(2), Notated.TempoMap).ShouldBe(5000, 0.01); // bar 4 at 0.5 s would go back in time
    }

    [Fact]
    public void The_relative_speed_stretches_the_song_outside_the_pinned_bars()
    {
        // #139: at 50 % without pins the bars last 4 s; one pin keeps its bar in place and the others follow the speed.
        var slow = BackingAlignment.Of(Notated, [], 300, 0.5);
        (slow.OffsetMs, slow.AudioMsAt(Bar(4), Notated.TempoMap)).ShouldBe((300.0, 16300.0));
        var fast = BackingAlignment.Of(Notated, [new BackingAnchor(2, 5500)], 0, 2);
        (fast.OffsetMs, fast.AudioMsAt(Bar(4), Notated.TempoMap)).ShouldBe((3500.0, 7500.0));

        // Two pins: exact between them, the speed before the first and after the last.
        var pinned = BackingAlignment.Of(Notated, [new BackingAnchor(2, 6000), new BackingAnchor(4, 10000)], 0, 0.8);
        pinned.AudioMsAt(Bar(3), Notated.TempoMap).ShouldBe(8000, 0.01);
        pinned.AudioMsAt(Bar(1), Notated.TempoMap).ShouldBe(6000 - 2500, 0.01);
        pinned.AudioMsAt(Bar(6), Notated.TempoMap).ShouldBe(10000 + 5000, 0.01);
    }
}
