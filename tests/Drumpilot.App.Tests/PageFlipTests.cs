using Drumpilot.App.Views;

namespace Drumpilot.App.Tests;

/// <summary>Page mode of the play view: which row is at the top of the page.</summary>
public sealed class PageFlipTests
{
    // Ten rows of 100 px each on a page of 300 px: three rows fit.
    private static readonly double[] Tops = [.. Enumerable.Range(0, 10).Select(i => i * 100.0)];
    private static readonly double[] Bottoms = [.. Tops.Select(t => t + 100)];

    // The top row after the cursor went through these rows, one after the other.
    private static List<int> PageTops(IEnumerable<int> cursorRows, (int, int)? loop)
    {
        var (top, seen) = (0, new List<int>());
        foreach (var row in cursorRows)
            seen.Add(top = PageFlip.NextTop(Tops, Bottoms, 300, top, row, loop));
        return seen;
    }

    [Fact]
    public void The_page_turns_when_the_cursor_reaches_its_last_row()
    {
        PageTops([0, 1, 2, 3, 4, 5], null).ShouldBe([0, 0, 2, 2, 4, 4]); // the row played stays on screen with what follows
        PageTops([0, 1, 2, 0], null).ShouldBe([0, 0, 2, 0]); // back to the start
        PageTops([8, 9], null).ShouldBe([8, 8]); // the last page does not turn
    }

    [Fact]
    public void A_loop_that_fits_on_a_page_keeps_it_round_after_round()
    {
        // #164: a loop over rows 1–3, three rounds. It used to turn to row 3 at the loop's end and back to row 1 at its start,
        // every round: the notation jumped up and down.
        int[] rounds = [1, 2, 3, 1, 2, 3, 1, 2, 3];
        PageTops(rounds, null).ShouldBe([0, 2, 2, 1, 1, 3, 1, 1, 3]); // without the loop
        PageTops(rounds, (1, 3)).ShouldBe([1, 1, 1, 1, 1, 1, 1, 1, 1]); // once on the loop's first row, the page stays

        PageTops([0, 1, 0, 1], (0, 1)).ShouldBe([0, 0, 0, 0]); // already on the page: it does not move at all
        PageTops([4, 5, 6, 4], (4, 6)).ShouldBe([4, 4, 4, 4]); // further down: the loop's first row comes to the top
    }

    [Fact]
    public void A_loop_longer_than_a_page_turns_as_the_song_does()
    {
        PageTops([1, 2, 3, 4, 5, 1], (1, 5)).ShouldBe([0, 2, 2, 4, 4, 1]);
    }
}
