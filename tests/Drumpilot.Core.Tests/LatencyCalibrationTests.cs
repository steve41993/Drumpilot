using Drumpilot.Core.Judging;

namespace Drumpilot.Core.Tests;

/// <summary>#28: the play-along test.</summary>
public class LatencyCalibrationTests
{
    [Fact]
    public void Clicks_at_90_bpm_with_four_counted_in()
    {
        var calibration = new LatencyCalibration();
        calibration.IntervalMs.ShouldBe(666.667, 0.001);
        calibration.Measured.ShouldBe(12);
        calibration.Add(14).ShouldBeNull(); // count-in
        calibration.Add(3 * 666.667 + 10).ShouldBeNull();
        calibration.Add(4 * 666.667 + 14)!.ShouldSatisfyAllConditions(t => t.Click.ShouldBe(4), t => t.OffsetMs.ShouldBe(14, 0.01));
    }

    [Fact]
    public void Each_click_takes_one_hit_and_strays_are_ignored()
    {
        var calibration = new LatencyCalibration();
        calibration.Add(5 * 666.667 + 12).ShouldNotBeNull();
        calibration.Add(5 * 666.667 + 40).ShouldBeNull(); // a second hit on the same click
        calibration.Add(16 * 666.667).ShouldBeNull(); // after the last click
        calibration.Valid.Count.ShouldBe(1);
    }

    [Fact]
    public void Mean_spread_and_the_split_into_hardware_and_player()
    {
        var calibration = new LatencyCalibration();
        double[] offsets = [13, 16, 11, 15, 18, 12, 14, 17, 12, 14];
        for (var i = 0; i < offsets.Length; i++)
            calibration.Add(calibration.ClickMs(4 + i) + offsets[i]);
        calibration.MeanMs!.Value.ShouldBe(14.2, 0.001);
        calibration.SpreadMs!.Value.ShouldBe(2.3, 0.05);
        calibration.IsConsistent.ShouldBeTrue();
        var (hardware, player) = calibration.Split(outputLatencyMs: 5.8, inputLatencyMs: 3)!.Value;
        hardware.ShouldBe(8.8, 0.001);
        player.ShouldBe(5.4, 0.001); // the rest: the player hits 5.4 ms late
    }

    [Fact]
    public void Uneven_or_too_few_taps_are_not_consistent()
    {
        var uneven = new LatencyCalibration();
        double[] offsets = [-30, 25, 0, 40, -20, 10];
        for (var i = 0; i < offsets.Length; i++)
            uneven.Add(uneven.ClickMs(4 + i) + offsets[i]);
        uneven.IsConsistent.ShouldBeFalse();

        var few = new LatencyCalibration();
        few.Add(few.ClickMs(4) + 10);
        few.Add(few.ClickMs(5) + 11);
        few.IsConsistent.ShouldBeFalse(); // fewer than half of the 12 measured clicks
        new LatencyCalibration().Split(5, 3).ShouldBeNull();
    }
}
