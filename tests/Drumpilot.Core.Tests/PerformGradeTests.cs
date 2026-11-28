using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#40: the overall grade of a Perform run from its timing score.</summary>
public class PerformGradeTests
{
    [Theory]
    [InlineData(100, 0, PerformGrade.S)]
    [InlineData(90, 0, PerformGrade.S)]
    [InlineData(95, 1, PerformGrade.A)] // S needs every note
    [InlineData(80, 3, PerformGrade.A)]
    [InlineData(79.9, 0, PerformGrade.B)]
    [InlineData(70, 0, PerformGrade.B)]
    [InlineData(60, 0, PerformGrade.C)]
    [InlineData(50, 0, PerformGrade.D)]
    [InlineData(49.9, 0, PerformGrade.F)]
    [InlineData(0, 10, PerformGrade.F)]
    public void The_grade_follows_the_score(double score, int missed, PerformGrade expected) =>
        PerformGrades.Of(score, missed).ShouldBe(expected);

    [Fact]
    public void A_run_without_notes_is_F() => PerformGrades.Of(new JudgingTally()).ShouldBe(PerformGrade.F);

    private static JudgingTally Tally(int perfect, int early = 0, int missed = 0)
    {
        var tally = new JudgingTally();
        for (var i = 0; i < perfect + early; i++)
            tally.Add(new Judgement(i < perfect ? Rating.Perfect : Rating.Early, new ExpectedNote(i, i * 250, DrumInstrument.Snare), null, 0));
        for (var i = 0; i < missed; i++)
            tally.Add(new Judgement(Rating.Missed, new ExpectedNote(100 + i, 0, DrumInstrument.Snare), null, null));
        return tally;
    }

    [Fact]
    public void The_overall_score_weighs_timing_dynamics_consistency_and_ornaments()
    {
        // #51: timing 100 (70 %), dynamics 50 (15 %), consistency 100 (10 %), ornaments 0 (5 %) → 87.5: an A.
        var tally = Tally(perfect: 10);
        tally.Add(new Judgement(Rating.Ornament, new ExpectedNote(0, 0, DrumInstrument.Snare), null, null)
        {
            Ornament = new OrnamentOutcome(OrnamentKind.Flam, false, 0, 1),
        });
        var dynamics = new DynamicsSummary(4, 2, 0.1, null, new Dictionary<InstrumentGroup, double> { [InstrumentGroup.Snare] = 0.05 });
        var result = PerformGrades.Result(tally, dynamics);
        result.ShouldBe(new PerformResult(100, 50, 100, 0, 87.5, PerformGrade.A));
    }

    [Fact]
    public void Parts_a_song_does_not_have_drop_out()
    {
        // No accents, ghosts or ornaments: dynamics and ornaments drop out; timing 90 and consistency 50 → (90 × 0.7 + 50 × 0.1) / 0.8.
        var tally = Tally(perfect: 8, early: 2); // score (800 + 100) / 10 = 90
        var dynamics = new DynamicsSummary(10, 10, null, null, new Dictionary<InstrumentGroup, double> { [InstrumentGroup.Snare] = 0.25 });
        var result = PerformGrades.Result(tally, dynamics);
        (result.Dynamics, result.Ornaments, result.Consistency).ShouldBe((null, null, 50.0));
        result.Overall.ShouldBe(85, 1e-9);
        result.Grade.ShouldBe(PerformGrade.A);
        PerformGrades.Result(tally, DynamicsSummary.Empty).ShouldBe(new PerformResult(90, null, null, null, 90, PerformGrade.S)); // timing only
    }

    [Fact]
    public void S_still_needs_every_note()
    {
        var result = PerformGrades.Result(Tally(perfect: 99, missed: 1), DynamicsSummary.Empty);
        (result.Overall, result.Grade).ShouldBe((99.0, PerformGrade.A));
    }

    [Theory]
    [InlineData(0.05, 100)]
    [InlineData(0.10, 100)]
    [InlineData(0.25, 50)]
    [InlineData(0.40, 0)]
    [InlineData(0.60, 0)]
    public void Consistency_falls_from_10_to_40_percent_spread(double spread, double score) =>
        PerformGrades.Consistency(new Dictionary<InstrumentGroup, double> { [InstrumentGroup.HiHat] = spread })!.Value.ShouldBe(score, 1e-9);
}
