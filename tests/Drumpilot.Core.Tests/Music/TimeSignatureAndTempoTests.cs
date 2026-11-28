using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Music;

public class TimeSignatureTests
{
    [Theory]
    [InlineData(4, 4, 3840)]
    [InlineData(3, 4, 2880)]
    [InlineData(6, 8, 2880)]
    [InlineData(7, 8, 3360)]
    [InlineData(5, 16, 1200)]
    [InlineData(2, 2, 3840)]
    public void Ticks_per_measure_follow_the_signature(int numerator, int denominator, long expected) =>
        new TimeSignature(numerator, denominator).TicksPerMeasure.ShouldBe(expected);

    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 3)]
    [InlineData(4, 0)]
    [InlineData(4, 64)]
    public void Invalid_signatures_are_rejected(int numerator, int denominator) =>
        Should.Throw<ArgumentOutOfRangeException>(() => new TimeSignature(numerator, denominator));

    [Fact]
    public void Triplets_down_to_32nd_triplets_land_on_whole_ticks() =>
        (Ticks.PerQuarter % 12).ShouldBe(0); // 12 thirty-second triplets per quarter
}

public class TempoMapTests
{
    [Fact]
    public void Constant_tempo_converts_ticks_to_seconds()
    {
        var map = new TempoMap(120);
        map.ToSeconds(960).ShouldBe(0.5, 1e-9);
        map.ToSeconds(3840).ShouldBe(2.0, 1e-9);
    }

    [Fact]
    public void Tempo_change_applies_from_its_tick()
    {
        // One bar at 120 BPM (2 s), then 60 BPM (1 s per quarter).
        var map = new TempoMap(120, [new TempoChange(3840, 60)]);
        map.ToSeconds(3840).ShouldBe(2.0, 1e-9);
        map.ToSeconds(3840 + 960).ShouldBe(3.0, 1e-9);
        map.TempoAt(3839).ShouldBe(120);
        map.TempoAt(3840).ShouldBe(60);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1234.5)]
    [InlineData(3840)]
    [InlineData(10000)]
    [InlineData(-960)]
    public void Seconds_and_ticks_round_trip(double tick)
    {
        var map = new TempoMap(100, [new TempoChange(3840, 140), new TempoChange(7680, 70)]);
        map.ToTicks(map.ToSeconds(tick)).ShouldBe(tick, 1e-6);
    }

    [Fact]
    public void Negative_ticks_use_the_initial_tempo_for_count_ins()
    {
        var map = new TempoMap(60);
        map.ToSeconds(-3840).ShouldBe(-4.0, 1e-9);
    }

    [Fact]
    public void Later_change_at_the_same_tick_wins()
    {
        var map = new TempoMap(120, [new TempoChange(0, 90), new TempoChange(960, 100), new TempoChange(960, 110)]);
        map.TempoAt(0).ShouldBe(90);
        map.TempoAt(960).ShouldBe(110);
        map.Changes.Count.ShouldBe(2);
    }

    [Fact]
    public void Scaling_slows_down_every_segment()
    {
        var map = new TempoMap(120, [new TempoChange(3840, 60)]).Scaled(0.5);
        map.ToSeconds(3840).ShouldBe(4.0, 1e-9);
        map.ToSeconds(3840 + 960).ShouldBe(6.0, 1e-9);
    }
}
