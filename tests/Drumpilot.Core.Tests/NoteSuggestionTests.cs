using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#128: applying an assistant's accepted cleanups to an imported song.</summary>
public sealed class NoteSuggestionTests
{
    private static Song Song(params Note[] notes) => new() { Metadata = new SongMetadata("Tab"), Measures = [new Measure { Notes = notes }] };

    [Fact]
    public void A_pedal_hi_hat_becomes_a_hand_one_a_crash_goes_and_an_open_hi_hat_closes()
    {
        var song = Song(new Note(0, DrumInstrument.HiHat), new Note(480, DrumInstrument.HiHatPedal), new Note(0, DrumInstrument.Crash2),
            new Note(960, DrumInstrument.HiHat, Articulation: Articulation.Open));
        var result = NoteSuggestion.Apply(song,
        [
            new(1, 480, DrumInstrument.HiHatPedal, DrumInstrument.HiHat, null, false, "hand hi-hat", 0.9),
            new(1, 0, DrumInstrument.Crash2, null, null, true, "stacked", 0.8),
            new(1, 960, DrumInstrument.HiHat, null, Articulation.None, false, "closed", 0.6),
        ]);
        result.Measures[0].Notes.ShouldBe([new Note(0, DrumInstrument.HiHat), new Note(480, DrumInstrument.HiHat), new Note(960, DrumInstrument.HiHat)]);
        song.Measures[0].Notes.Count.ShouldBe(4); // the original stays
    }

    [Fact]
    public void Flags_missing_notes_and_doubles_change_nothing()
    {
        var song = Song(new Note(0, DrumInstrument.Crash1), new Note(0, DrumInstrument.Ride), new Note(480, DrumInstrument.Snare, Sticking: Sticking.Right));
        NoteSuggestion.Apply(song,
        [
            new(1, 0, DrumInstrument.Ride, null, null, true, "crash and ride: intended?", 0.3), // a flag only
            new(1, 0, DrumInstrument.Ride, DrumInstrument.Crash1, null, false, "would double the crash", 0.9),
            new(2, 0, DrumInstrument.Snare, null, null, true, "no bar 2", 0.9),
            new(1, 240, DrumInstrument.Snare, null, null, true, "no note there", 0.9),
        ]).Measures[0].Notes.ShouldBe(song.Measures[0].Notes);

        // A hand note moved to a foot loses its sticking.
        NoteSuggestion.Apply(song, [new(1, 480, DrumInstrument.Snare, DrumInstrument.Kick, null, false, "kick", 0.9)])
            .Measures[0].Notes.Single(n => n.Instrument == DrumInstrument.Kick).Sticking.ShouldBe(Sticking.None);
    }

    [Theory]
    [InlineData(0.49, true, false)]
    [InlineData(0.5, false, false)]
    [InlineData(0.9, true, true)]
    public void Below_half_or_without_a_change_it_is_a_flag(double confidence, bool remove, bool unchanged)
    {
        var s = new NoteSuggestion(1, 0, DrumInstrument.Snare, null, null, remove && !unchanged, "x", confidence);
        s.IsFlagOnly.ShouldBe(confidence < 0.5 || !(remove && !unchanged));
    }
}
