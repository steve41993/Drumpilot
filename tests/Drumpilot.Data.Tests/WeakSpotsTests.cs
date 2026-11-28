using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Data.Tests;

/// <summary>#70: the coach's weak spots from the stored hits.</summary>
public sealed class WeakSpotsTests
{
    private static IEnumerable<(int, Rating, DrumInstrument?, DrumInstrument?, double?)> Notes(int bpm, DrumInstrument instrument, int count, Rating rating, double offset) =>
        Enumerable.Repeat((bpm, rating, (DrumInstrument?)instrument, (DrumInstrument?)instrument, rating == Rating.Missed ? (double?)null : offset), count);

    [Fact]
    public void A_snare_that_rushes_only_at_fast_tempi_shows_in_its_tempo_band()
    {
        var hits = Notes(80, DrumInstrument.Snare, 30, Rating.Perfect, 1)
            .Concat(Notes(130, DrumInstrument.Snare, 20, Rating.Early, -25))
            .Concat(Notes(130, DrumInstrument.Snare, 10, Rating.Perfect, -5))
            .Concat(Notes(130, DrumInstrument.Kick, 30, Rating.Perfect, 0))
            .Concat(Notes(130, DrumInstrument.Kick, 5, Rating.Missed, 0))
            .Append((130, Rating.Wrong, null, DrumInstrument.Kick, 0))
            .Concat(Notes(130, DrumInstrument.HiHat, 5, Rating.Late, 20)) // too few for a band
            .ToList();
        var report = WeakSpots.From(3, hits);

        (report.Runs, report.Notes).ShouldBe((3, 100));
        report.Instruments.Select(s => s.Instrument).ShouldBe([DrumInstrument.HiHat, DrumInstrument.Snare, DrumInstrument.Kick]); // worst first
        var snare = report.Instruments.Single(s => s.Instrument == DrumInstrument.Snare);
        (snare.Notes, snare.PerfectShare, snare.Early).ShouldBe((60, 0.667, 20));
        snare.MeanOffsetMs.ShouldBe(-8.7); // (30·1 − 20·25 − 10·5) / 60 = −8.67
        snare.Tendency.ShouldBe("rushes");
        var kick = report.Instruments.Single(s => s.Instrument == DrumInstrument.Kick);
        (kick.Missed, kick.Wrong, kick.MeanOffsetMs, kick.Tendency).ShouldBe((5, 1, 0.0, "on time"));

        report.ByTempo.Where(s => s.Instrument == DrumInstrument.Snare).Select(s => (s.Band, s.MeanOffsetMs))
            .ShouldBe([("80–99 BPM", (double?)1), ("120–139 BPM", (double?)-18.3)]); // (−20·25 − 10·5) / 30
        report.ByTempo.ShouldNotContain(s => s.Instrument == DrumInstrument.HiHat);
    }

    [Fact]
    public void No_runs_no_spots() => WeakSpots.From(0, []).ShouldSatisfyAllConditions(
        r => r.Instruments.ShouldBeEmpty(), r => r.ByTempo.ShouldBeEmpty(), r => r.Notes.ShouldBe(0));
}
