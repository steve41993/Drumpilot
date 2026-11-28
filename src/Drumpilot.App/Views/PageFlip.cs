namespace Drumpilot.App.Views;

/// <summary>
/// Page mode of the play view: which system (row of measures) is at the top of the page. The page shows the rows from the top
/// row that fit; when the cursor reaches the last of them (and more follow), that row becomes the top of the next page, so the
/// player still sees what they play. Going back (a seek, a loop's next round) puts the cursor's row on top.
/// </summary>
internal static class PageFlip
{
    /// <param name="rowTops">Where each row's page starts (its top with the room above it), in order.</param>
    /// <param name="rowBottoms">Where each row ends (with the room below it).</param>
    /// <param name="viewport">The height of the page.</param>
    /// <param name="topRow">The row at the top now.</param>
    /// <param name="row">The cursor's row.</param>
    /// <param name="loop">The first and last row of the loop that plays, or null.</param>
    public static int NextTop(IReadOnlyList<double> rowTops, IReadOnlyList<double> rowBottoms, double viewport, int topRow, int row, (int First, int Last)? loop)
    {
        var lastVisible = topRow;
        while (lastVisible + 1 < rowTops.Count && rowBottoms[lastVisible + 1] - rowTops[topRow] <= viewport)
            lastVisible++;
        if (loop is { } l && row >= l.First && row <= l.Last && rowBottoms[l.Last] - rowTops[l.First] <= viewport)
        {
            // #164: what follows a loop's last bar is its first, so a loop that fits on a page keeps that page round after
            // round (it used to flip on at the loop's end and back at its start, every round).
            return l.First >= topRow && l.Last <= lastVisible ? topRow : l.First;
        }
        return row < topRow ? row : row >= lastVisible && lastVisible + 1 < rowTops.Count ? row : topRow;
    }
}
