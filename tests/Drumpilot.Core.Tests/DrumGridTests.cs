using Drumpilot.Core.Content;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#69: the step grid as text, for assistants reading and writing exercises.</summary>
public sealed class DrumGridTests
{
    [Fact]
    public void Grid_text_makes_bars_with_their_symbols_and_sticking()
    {
        var bars = DrumGrid.ParseBars("""
            HiHat: x-x-x-x- x-x-x-x- | x-x-x-x- x-x-o---
            snare: ----X--- ----g--- | ----x--- ----x---
            Kick:  x------- x-x----- |
            Sticking: R-L-R-L- R-L-R-L-
            """);
        bars.Count.ShouldBe(2);
        var first = bars[0];
        first.Notes.Count(n => n.Instrument == DrumInstrument.HiHat).ShouldBe(8);
        first.Notes.Single(n => n.Instrument == DrumInstrument.Snare && n.Offset == 960).Dynamic.ShouldBe(Dynamic.Accent);
        first.Notes.Single(n => n.Instrument == DrumInstrument.Snare && n.Offset == 2880).Dynamic.ShouldBe(Dynamic.Ghost);
        first.Notes.First(n => n.Instrument == DrumInstrument.HiHat).Sticking.ShouldBe(Sticking.Right);
        first.Notes.Single(n => n.Instrument == DrumInstrument.Kick && n.Offset == 0).Sticking.ShouldBe(Sticking.None); // a foot
        bars[1].Notes.Single(n => n.Instrument == DrumInstrument.HiHat && n.Offset == 2880).Articulation.ShouldBe(Articulation.Open);
        bars[1].Notes.ShouldNotContain(n => n.Instrument == DrumInstrument.Kick);
    }

    [Theory]
    [InlineData("Snare ----x---", "is not \"Instrument: steps\"")]
    [InlineData("Bongo: x---", "\"Bongo\" is not an instrument")]
    [InlineData("Snare: x--q", "'q' in the Snare line")]
    [InlineData("Snare: x---\nKick: x-------", "The Kick line has 8 steps, the bar 4")]
    [InlineData("Snare: x-x-x-x", "7 steps do not divide")]
    public void A_mistake_in_the_grid_is_named(string grid, string message) =>
        Should.Throw<ArgumentException>(() => DrumGrid.ParseBars(grid)).Message.ShouldContain(message);

    [Fact]
    public void Every_starter_bar_reads_back_from_its_grid_text()
    {
        // What library_item shows is what exercise_create takes: written and read again, a bar has the same notes.
        static string Key(Note n) => $"{n.Offset} {n.Instrument} {n.Zone} {n.Dynamic} {n.Articulation} {n.Sticking}";
        var bars = StarterLibrary.Courses.SelectMany(c => c.Exercises).SelectMany(e => e.Song.Measures).ToList();
        foreach (var bar in bars)
        {
            var lines = DrumGrid.Write(bar).ShouldNotBeNull();
            var back = DrumGrid.ParseBars(string.Join('\n', lines)).ShouldHaveSingleItem();
            back.Notes.Select(Key).Order().ShouldBe(bar.Notes.Select(Key).Order(), string.Join('\n', lines));
        }
    }

    [Fact]
    public void A_bar_off_the_grid_or_in_another_metre_has_no_grid_text()
    {
        DrumGrid.Write(new Measure { Notes = [new Note(7, DrumInstrument.Snare)] }).ShouldBeNull();
        DrumGrid.Write(new Measure { TimeSignature = new TimeSignature(3, 4), Notes = [new Note(0, DrumInstrument.Snare)] }).ShouldBeNull();
    }
}
