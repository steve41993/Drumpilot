using Drumpilot.Core.Music;

namespace Drumpilot.Core.Content;

/// <summary>
/// Writes a 4/4 bar as step grids (#56): one line per instrument, one character per step; spaces only group the steps. A bar has
/// steps that divide it evenly, e.g. 16 (16ths), 12 (8th triplets), 24 (16th triplets) or 32.
/// <list type="bullet">
/// <item><c>-</c> or <c>.</c> rest, <c>x</c> a note, <c>X</c> accented, <c>g</c> ghost</item>
/// <item><c>f</c> flam, <c>F</c> accented flam, <c>d</c> drag, <c>z</c> buzz</item>
/// <item><c>o</c> open hi-hat, <c>c</c> cross-stick, <c>b</c> bell (ride)</item>
/// </list>
/// The sticking line puts <c>R</c> or <c>L</c> on the hand notes of a step.
/// </summary>
public static class DrumGrid
{
    public static Measure Bar(int steps, string? sticking, params (DrumInstrument Instrument, string Line)[] lines)
    {
        var length = TimeSignature.FourFour.TicksPerMeasure;
        if (steps <= 0 || length % steps != 0)
            throw new ArgumentException($"{steps} steps do not divide a 4/4 bar.", nameof(steps));
        var step = length / steps;
        var hands = Steps(sticking ?? "", steps, "sticking");
        var notes = new List<Note>();
        foreach (var (instrument, line) in lines)
        {
            var cells = Steps(line, steps, instrument.ToString());
            for (var i = 0; i < steps; i++)
            {
                if (cells[i] is '-' or '.')
                    continue;
                var (zone, dynamic, articulation) = cells[i] switch
                {
                    'x' => (Zone.Default, Dynamic.Normal, Articulation.None),
                    'X' => (Zone.Default, Dynamic.Accent, Articulation.None),
                    'g' => (Zone.Default, Dynamic.Ghost, Articulation.None),
                    'f' => (Zone.Default, Dynamic.Normal, Articulation.Flam),
                    'F' => (Zone.Default, Dynamic.Accent, Articulation.Flam),
                    'd' => (Zone.Default, Dynamic.Normal, Articulation.Drag),
                    'z' => (Zone.Default, Dynamic.Normal, Articulation.Buzz),
                    'o' => (Zone.Default, Dynamic.Normal, Articulation.Open),
                    'c' => (Zone.CrossStick, Dynamic.Normal, Articulation.None),
                    'b' => (Zone.Bell, Dynamic.Normal, Articulation.None),
                    var other => throw new ArgumentException($"'{other}' in the {instrument} line is not a grid symbol."),
                };
                var hand = instrument.IsFoot() ? Sticking.None : hands[i] switch
                {
                    'R' => Sticking.Right,
                    'L' => Sticking.Left,
                    _ => Sticking.None,
                };
                notes.Add(new Note(i * step, instrument, zone, dynamic, articulation, hand));
            }
        }
        return new Measure { Notes = notes };
    }

    /// <summary>
    /// Bars from grid text (#69: an exercise written by an assistant): one line per instrument, <c>Snare: ----x-------x---</c>, its
    /// bars separated by <c>|</c>, and an optional <c>Sticking: R-L-…</c> line. The instrument names are those of
    /// <see cref="DrumInstrument"/>, in any case. Every bar has the step count of the first bar of the first line.
    /// </summary>
    /// <exception cref="ArgumentException">A line without "name:", an unknown instrument, a symbol that is not one, or a bar too long.</exception>
    public static IReadOnlyList<Measure> ParseBars(string text)
    {
        var rows = new List<(DrumInstrument Instrument, string[] Bars)>();
        string[] sticking = [];
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                throw new ArgumentException($"\"{line}\" is not \"Instrument: steps\".");
            var name = line[..colon].Trim();
            var bars = line[(colon + 1)..].Split('|').Select(b => b.Trim()).ToArray();
            if (name.Equals("sticking", StringComparison.OrdinalIgnoreCase))
                sticking = bars;
            else if (Enum.TryParse<DrumInstrument>(name.Replace(" ", "", StringComparison.Ordinal), ignoreCase: true, out var instrument)
                     && Enum.IsDefined(instrument))
                rows.Add((instrument, bars));
            else
                throw new ArgumentException($"\"{name}\" is not an instrument; use one of {string.Join(", ", Enum.GetNames<DrumInstrument>())}.");
        }
        if (rows.Count == 0)
            throw new ArgumentException("The grid has no instrument lines.");
        var steps = rows[0].Bars[0].Replace(" ", "", StringComparison.Ordinal).Length;
        var count = rows.Max(r => r.Bars.Length);
        return [.. Enumerable.Range(0, count).Select(i => Bar(steps, i < sticking.Length ? sticking[i] : null,
            [.. rows.Select(r => (r.Instrument, i < r.Bars.Length ? r.Bars[i] : ""))]))];
    }

    /// <summary>
    /// A 4/4 bar as grid lines (#69: an assistant reads an exercise): the finest of 16, 12, 24, 32 or 48 steps that holds every note,
    /// one line per instrument in the order of <see cref="DrumInstrument"/>, and a sticking line when the bar has one. Null for another
    /// time signature or notes off that grid.
    /// </summary>
    public static IReadOnlyList<string>? Write(Measure bar)
    {
        var length = TimeSignature.FourFour.TicksPerMeasure;
        if (bar.TimeSignature != TimeSignature.FourFour)
            return null;
        int[] choices = [16, 12, 24, 32, 48];
        if (choices.FirstOrDefault(s => length % s == 0 && bar.Notes.All(n => n.Offset % (length / s) == 0 && n.Offset < length)) is not (> 0 and var steps))
            return null;
        var step = length / steps;
        var lines = new List<string>();
        foreach (var group in bar.Notes.GroupBy(n => n.Instrument).OrderBy(g => g.Key))
        {
            var cells = new string('-', steps).ToCharArray();
            foreach (var n in group)
                cells[n.Offset / step] = Symbol(n);
            lines.Add($"{group.Key}: {Grouped(cells, steps)}");
        }
        if (bar.Notes.Any(n => n.Sticking != Sticking.None))
        {
            var hands = new string('-', steps).ToCharArray();
            foreach (var n in bar.Notes.Where(n => n.Sticking != Sticking.None))
                hands[n.Offset / step] = n.Sticking == Sticking.Right ? 'R' : 'L';
            lines.Add($"Sticking: {Grouped(hands, steps)}");
        }
        return lines;
    }

    // A space after every beat, so the steps read in groups.
    private static string Grouped(char[] cells, int steps) =>
        string.Join(' ', cells.Chunk(steps / 4).Select(c => new string(c)));

    private static char Symbol(Note n) => (n.Articulation, n.Dynamic, n.Zone) switch
    {
        (Articulation.Flam, Dynamic.Accent, _) => 'F',
        (Articulation.Flam, _, _) => 'f',
        (Articulation.Drag, _, _) => 'd',
        (Articulation.Buzz, _, _) => 'z',
        (Articulation.Open, _, _) => 'o',
        (_, _, Zone.CrossStick) => 'c',
        (_, _, Zone.Bell) => 'b',
        (_, Dynamic.Accent, _) => 'X',
        (_, Dynamic.Ghost, _) => 'g',
        _ => 'x',
    };

    // The line without spaces, padded with rests; longer than the bar is a mistake in the content.
    private static string Steps(string line, int steps, string name)
    {
        var cells = line.Replace(" ", "", StringComparison.Ordinal);
        if (cells.Length > steps)
            throw new ArgumentException($"The {name} line has {cells.Length} steps, the bar {steps}.");
        return cells.PadRight(steps, '-');
    }
}
