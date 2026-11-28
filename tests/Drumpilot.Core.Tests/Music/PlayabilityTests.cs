using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Music;

/// <summary>#127: note clusters a drummer cannot play.</summary>
public class PlayabilityTests
{
    private static Song SongOf(params Note[][] measures) => new()
    {
        Metadata = new SongMetadata("test"),
        Measures = measures.Select(notes => new Measure { Notes = notes }).ToList(),
    };

    [Fact]
    public void Three_hands_are_too_many_limbs()
    {
        // The "Wo bist du" intro: crash 1, crash 2 and splash on 1, with kick and hi-hat pedal.
        var song = SongOf(
        [
            new Note(0, DrumInstrument.Crash1), new Note(0, DrumInstrument.Crash2), new Note(0, DrumInstrument.Splash),
            new Note(0, DrumInstrument.Kick), new Note(0, DrumInstrument.HiHatPedal),
            new Note(480, DrumInstrument.Snare), new Note(480, DrumInstrument.Tom1), new Note(480, DrumInstrument.FloorTom),
        ]);
        var clusters = Playability.Check(song);
        clusters.Count.ShouldBe(2);
        clusters[0].ShouldBe(clusters[0] with { MeasureIndex = 0, Offset = 0, Problem = ClusterProblem.TooManyLimbs });
        clusters[0].Instruments.ShouldBe([DrumInstrument.Crash1, DrumInstrument.Crash2, DrumInstrument.Splash, DrumInstrument.HiHatPedal, DrumInstrument.Kick],
            ignoreOrder: true);
        (clusters[1].Offset, clusters[1].Problem).ShouldBe((480L, ClusterProblem.TooManyLimbs));
    }

    [Fact]
    public void Two_cymbals_at_once_are_stacked()
    {
        // "Puppe" and "In The Shadows": crash 2 with ride or china, over the kick.
        var song = SongOf(
            [new Note(0, DrumInstrument.Kick)],
            [new Note(1920, DrumInstrument.Crash2), new Note(1920, DrumInstrument.Ride), new Note(1920, DrumInstrument.Kick)],
            [new Note(0, DrumInstrument.Crash2), new Note(0, DrumInstrument.China), new Note(0, DrumInstrument.Kick)]);
        var clusters = Playability.Check(song);
        clusters.Select(c => (c.MeasureIndex, c.Offset, c.Problem)).ShouldBe([(1, 1920L, ClusterProblem.StackedCymbals), (2, 0L, ClusterProblem.StackedCymbals)]);
    }

    [Fact]
    public void Four_limbs_are_fine()
    {
        // Crash and snare in the hands, kick and hi-hat pedal with the feet; hi-hat with a cymbal; one pad in two zones.
        var song = SongOf(
        [
            new Note(0, DrumInstrument.Crash1), new Note(0, DrumInstrument.Snare), new Note(0, DrumInstrument.Kick), new Note(0, DrumInstrument.HiHatPedal),
            new Note(480, DrumInstrument.HiHat), new Note(480, DrumInstrument.Ride), new Note(480, DrumInstrument.HiHatPedal),
            new Note(960, DrumInstrument.Ride), new Note(960, DrumInstrument.Ride, Zone.Bell), new Note(960, DrumInstrument.Snare),
        ]);
        Playability.Check(song).ShouldBeEmpty();
        Playability.Check(SampleSongs.RockGrooveWithFill()).ShouldBeEmpty();
    }
}
