using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#49: dynamics by relative contrast (docs/judging.md#dynamics-m6).</summary>
public class DynamicsTests
{
    private static int _id;

    private static Judgement Hit(int velocity, Dynamic dynamic = Dynamic.Normal, int bar = 0, DrumInstrument instrument = DrumInstrument.HiHat,
        Rating rating = Rating.Perfect)
    {
        var note = new ExpectedNote(_id++, 0, instrument) { Dynamic = dynamic, Bar = bar };
        return new Judgement(rating, note, new PlayedHit(0, instrument, Velocity: velocity), 0);
    }

    [Theory]
    [InlineData(100, Dynamic.Accent)] // +25 %: the edge counts
    [InlineData(99, Dynamic.Normal)]
    [InlineData(48, Dynamic.Ghost)] // −40 %
    [InlineData(49, Dynamic.Normal)]
    public void A_velocity_is_classified_against_the_reference(int velocity, Dynamic dynamic) =>
        Dynamics.Classify(velocity, 80).ShouldBe(dynamic);

    [Fact]
    public void Accented_8ths_are_judged_against_the_normal_ones_around_them()
    {
        // 8th hi-hats, accents on the beats: normal 80, accents 104 (+30 %), one accent too weak (90, +12.5 %).
        var run = new List<Judgement>
        {
            Hit(104, Dynamic.Accent), Hit(80), Hit(104, Dynamic.Accent), Hit(78), Hit(90, Dynamic.Accent), Hit(82), Hit(105, Dynamic.Accent), Hit(80),
        };
        var results = Dynamics.Judge(run);
        results.Count.ShouldBe(8);
        results.Single(r => r.Velocity == 90).Played.ShouldBe(Dynamic.Normal); // not loud enough for an accent
        results.Count(r => r.IsCorrect).ShouldBe(7);
        results[0].Reference.ShouldBe(80); // median of 80, 78, 82, 80

        var summary = Dynamics.Summarize(results);
        summary.Score!.Value.ShouldBe(87.5);
        summary.AccentContrast!.Value.ShouldBe((104 + 104 + 90 + 105) / 80.0 / 4 - 1, 1e-9);
        summary.GhostContrast.ShouldBeNull();
        summary.Spread[InstrumentGroup.HiHat].ShouldBeLessThan(DynamicsSettings.EvenSpread); // 78–82: even
    }

    [Fact]
    public void The_reference_is_the_same_group_within_one_bar()
    {
        // The snare's ghost notes against the snare backbeats of bars 3–5; the loud kick and the far bars do not count.
        var run = new List<Judgement>
        {
            Hit(120, bar: 0, instrument: DrumInstrument.Snare), // bar 0: too far from bar 4
            Hit(70, bar: 3, instrument: DrumInstrument.Snare), Hit(90, bar: 5, instrument: DrumInstrument.Snare),
            Hit(127, bar: 4, instrument: DrumInstrument.Kick),
            Hit(40, Dynamic.Ghost, bar: 4, instrument: DrumInstrument.Snare),
            Hit(30, Dynamic.Ghost, bar: 9, instrument: DrumInstrument.Snare), // no normal snare near bar 9: not judged
        };
        var ghost = Dynamics.Judge(run).Single(r => r.Note.Dynamic == Dynamic.Ghost);
        (ghost.Reference, ghost.Played, ghost.IsCorrect).ShouldBe((80.0, Dynamic.Ghost, true)); // 40 ≤ 80 × 0.6
        Dynamics.Summarize(Dynamics.Judge(run)).GhostContrast!.Value.ShouldBe(-0.5, 1e-9);
    }

    [Fact]
    public void Missed_and_wrong_notes_have_no_dynamics()
    {
        var run = new List<Judgement> { Hit(80), Hit(80, rating: Rating.Missed) with { Hit = null }, new(Rating.Wrong, null, new PlayedHit(0, DrumInstrument.Tom1), null) };
        Dynamics.Judge(run).Count.ShouldBe(1);
        Dynamics.Summarize([]).Score.ShouldBeNull();
    }

    [Fact]
    public void One_note_is_judged_live_against_what_was_played_so_far()
    {
        var run = new List<Judgement> { Hit(80), Hit(82) };
        var accent = Hit(110, Dynamic.Accent);
        run.Add(accent);
        Dynamics.JudgeOne(accent, run)!.Played.ShouldBe(Dynamic.Accent);
        Dynamics.JudgeOne(Hit(80, rating: Rating.Missed), run).ShouldBeNull();
    }

    [Fact]
    public void Uneven_normal_hits_have_a_large_spread()
    {
        var results = Dynamics.Judge([Hit(50), Hit(110), Hit(70), Hit(100)]);
        Dynamics.Summarize(results).Spread[InstrumentGroup.HiHat].ShouldBeGreaterThan(DynamicsSettings.EvenSpread);
    }
}
