namespace Drumpilot.Notation.Import.Sheet;

/// <summary>A five-line staff found on a page (#73), in page pixels.</summary>
/// <param name="Lines">The five lines' centres, top to bottom.</param>
/// <param name="Spacing">The distance between two lines: the unit every other size is measured in.</param>
/// <param name="Thickness">A line's thickness.</param>
internal sealed record Staff(IReadOnlyList<double> Lines, double Spacing, double Thickness, int Left, int Right)
{
    public double Top => Lines[0];
    public double Bottom => Lines[4];
    public double Middle => Lines[2];

    /// <summary>The y of a staff position (half-spaces below the top line, as <see cref="DrumGlyph.StaffLine"/>).</summary>
    public double Y(int staffLine) => Top + staffLine * Spacing / 2;

    /// <summary>The nearest staff position of a y.</summary>
    public int StaffLineAt(double y) => (int)Math.Round((y - Top) / (Spacing / 2));

    /// <summary>This staff moved by (dx, dy), e.g. into the coordinates of a cut-out band.</summary>
    public Staff Offset(int dx, int dy) => this with { Lines = Lines.Select(l => l + dy).ToList(), Left = Left + dx, Right = Right + dx };
}

/// <summary>Finds staves: five long horizontal lines at equal distances.</summary>
internal static class StaffFinder
{
    private const int MaxGap = 4;

    public static List<Staff> Find(InkMap page)
    {
        var minRun = Math.Max(60, page.Width / 5);
        // Rows that hold a long horizontal run, grouped into lines.
        var lines = new List<(int Top, int Bottom, int Left, int Right)>();
        (int Top, int Bottom, int Left, int Right)? current = null;
        for (var y = 0; y < page.Height; y++)
        {
            var (left, right) = LongestRun(page, y);
            if (right - left + 1 >= minRun)
            {
                current = current is { } c && c.Bottom == y - 1
                    ? (c.Top, y, Math.Min(c.Left, left), Math.Max(c.Right, right))
                    : (y, y, left, right);
                if (lines.Count > 0 && lines[^1].Top == current.Value.Top)
                    lines[^1] = current.Value;
                else
                    lines.Add(current.Value);
            }
            else
                current = null;
        }

        var staves = new List<Staff>();
        for (var i = 0; i + 4 < lines.Count;)
        {
            var five = lines.Skip(i).Take(5).ToList();
            var centres = five.Select(l => (l.Top + l.Bottom) / 2.0).ToList();
            var gaps = centres.Zip(centres.Skip(1), (a, b) => b - a).ToList();
            var spacing = gaps.Average();
            var thickness = five.Average(l => l.Bottom - l.Top + 1.0);
            var left = five.Select(l => l.Left).Order().ElementAt(2);
            var right = five.Select(l => l.Right).Order().ElementAt(2);
            var aligned = five.All(l => Math.Abs(l.Left - left) < spacing * 2 && Math.Abs(l.Right - right) < spacing * 2);
            if (spacing >= 4 && spacing <= 120 && gaps.All(g => Math.Abs(g - spacing) <= 0.2 * spacing + 1) && thickness < spacing / 2 && aligned)
            {
                staves.Add(new Staff(centres, spacing, thickness, left, right));
                i += 5;
            }
            else
                i++;
        }
        return staves;
    }

    private static (int Left, int Right) LongestRun(InkMap page, int y)
    {
        int best = 0, bestLeft = 0, bestRight = -1;
        for (var x = 0; x < page.Width;)
        {
            if (!page[x, y])
            {
                x++;
                continue;
            }
            // A run bridges gaps of a few pixels (anti-aliasing where a bar line or symbol meets the line).
            var start = x;
            var end = x;
            while (x < page.Width)
            {
                if (page[x, y])
                    end = x;
                else if (x - end > MaxGap)
                    break;
                x++;
            }
            if (end - start + 1 > best)
                (best, bestLeft, bestRight) = (end - start + 1, start, end);
        }
        return (bestLeft, bestRight);
    }
}
