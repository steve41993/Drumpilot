using Drumpilot.Notation.Import.Pdf;

namespace Drumpilot.Notation.Import.Sheet;

/// <summary>The shape of a notehead.</summary>
internal enum HeadKind
{
    Filled,
    Cross,
    CircleCross,

    /// <summary>A ring (half note) or a circle with a slash (half-open hi-hat).</summary>
    Open,

    /// <summary>A filled diamond (ride bell).</summary>
    Diamond,
}

/// <summary>A notehead read from the sheet.</summary>
/// <param name="StaffLine">Half-spaces below the top line (as <see cref="DrumGlyph.StaffLine"/>).</param>
internal sealed record SheetHead(int StaffLine, HeadKind Kind, bool Ghost, double X, double Y);

/// <summary>A chord (a stem with its heads) or a rest, with its written duration.</summary>
internal sealed class SheetEvent
{
    public double X { get; init; }
    public bool Rest { get; init; }

    /// <summary>Stem up (or a rest in the upper half): the hands' voice when a bar has two.</summary>
    public bool Up { get; init; }

    public List<SheetHead> Heads { get; init; } = [];

    /// <summary>The written value without dot and tuplet (ticks; a quarter is <see cref="Core.Music.Ticks.PerQuarter"/>); 0 = a whole-bar rest.</summary>
    public long Value { get; init; }

    public bool Dotted { get; set; }
    public bool Triplet { get; set; }
    public bool Accent { get; set; }

    /// <summary>An "o" above: open hi-hat.</summary>
    public bool Open { get; set; }

    public long Duration => (long)Math.Round(Value * (Dotted ? 1.5 : 1) * (Triplet ? 2 / 3.0 : 1));

    public override string ToString() => Rest
        ? $"rest {Value}{(Dotted ? "." : "")}{(Triplet ? "³" : "")} @{X:F0}"
        : $"{string.Join("+", Heads.Select(h => $"{h.Kind}{h.StaffLine}{(h.Ghost ? "g" : "")}"))} {Value}{(Dotted ? "." : "")}{(Triplet ? "³" : "")}{(Accent ? ">" : "")}{(Open ? "o" : "")} {(Up ? "up" : "down")} @{X:F0}";
}

/// <summary>A bar of a system, between two bar lines.</summary>
internal sealed class SheetBar
{
    public List<SheetEvent> Events { get; } = [];

    /// <summary>A time signature is written at the start of the bar.</summary>
    public bool Signature { get; set; }

    public bool RepeatStart { get; set; }
    public bool RepeatEnd { get; set; }

    /// <summary>A one-bar repeat sign: the bar plays the one before.</summary>
    public bool Simile { get; set; }

    public double Left { get; init; }
    public double Right { get; init; }
}

/// <summary>A staff read from a page: its bars, left to right.</summary>
internal sealed class SheetSystem
{
    public required int Page { get; init; }

    /// <summary>The staff in page pixels.</summary>
    public required Staff Staff { get; init; }

    public List<SheetBar> Bars { get; } = [];

    /// <summary>Labels written above the staff (e.g. "Fill 2"): sections starting at its first bar.</summary>
    public List<string> Sections { get; } = [];

    /// <summary>What was found, in page pixels (kind, box), for checking the reader.</summary>
    public List<(string Kind, int Left, int Top, int Right, int Bottom)> Found { get; } = [];
}

/// <summary>
/// Reads drum notation from a clean, computer-drawn page (#73): staves, bar lines, stems with their noteheads (filled, x, circled x,
/// open), beams and flags, dots, rests, tuplet numbers, accents, ghost-note brackets, the hi-hat "o", repeat signs and one-bar repeats.
/// Every size is measured in staff spaces, so the scale of the page does not matter. Scans and photos (#179) are not its job.
/// </summary>
internal static class SheetReader
{
    /// <param name="text">The page's text: words are blanked out first (titles and labels are not music; a tuplet number or a music font's
    /// glyph stays).</param>
    public static List<SheetSystem> Read(GreyBitmap page, int pageIndex, IReadOnlyList<PdfText>? text = null)
    {
        if (text is { Count: > 0 })
            page = WithoutWords(page, text);
        var staves = StaffFinder.Find(InkMap.From(page));
        var systems = new List<SheetSystem>();
        for (var i = 0; i < staves.Count; i++)
        {
            var staff = staves[i];
            var s = staff.Spacing;
            // The band of the staff: up to halfway to its neighbours, at most 7 spaces away.
            var top = (int)Math.Max(i > 0 ? (staves[i - 1].Bottom + staff.Top) / 2 : 0, staff.Top - 7 * s);
            var bottom = (int)Math.Min(i + 1 < staves.Count ? (staff.Bottom + staves[i + 1].Top) / 2 : page.Height, staff.Bottom + 7 * s);
            var left = Math.Max(0, staff.Left - (int)(2 * s));
            var right = Math.Min(page.Width, staff.Right + (int)(2 * s));
            var band = InkMap.From(page, left, top, right - left, bottom - top);
            var system = new SheetSystem { Page = pageIndex, Staff = staff };
            new StaffReader(band, staff.Offset(-left, -top), system, left, top).Read();
            systems.Add(system);
        }
        return systems;
    }

    private static GreyBitmap WithoutWords(GreyBitmap page, IReadOnlyList<PdfText> text)
    {
        var pixels = (byte[])page.Pixels.Clone();
        foreach (var run in text.Where(t => t.Text.Count(char.IsLetter) >= 2))
            for (var y = Math.Max(0, (int)run.Top - 1); y <= Math.Min(page.Height - 1, (int)run.Bottom + 1); y++)
                for (var x = Math.Max(0, (int)run.Left - 1); x <= Math.Min(page.Width - 1, (int)run.Right + 1); x++)
                    pixels[y * page.Width + x] = 255;
        return new GreyBitmap(page.Width, page.Height, pixels);
    }

    /// <summary>A vertical line: a stem or a bar line.</summary>
    /// <param name="Longest">The longest single column of ink in it: a straight line is ink along its whole length in one column.</param>
    private sealed record VLine(int Left, int Right, int Top, int Bottom, int Longest)
    {
        public double X => (Left + Right) / 2.0;
        public int Length => Bottom - Top + 1;
    }

    private sealed class Stem(VLine line)
    {
        public VLine Line { get; } = line;
        public List<SheetHead> Heads { get; } = [];
        public List<Blob> HeadBlobs { get; } = [];
        public bool Up { get; set; } = true;
        public int Beams { get; set; }
        public int Group { get; set; }
        public SheetEvent? Event { get; set; }

        /// <summary>The end away from the heads, where beams and flags are.</summary>
        public int BeamEnd => Up ? Line.Top : Line.Bottom;
    }

    private sealed class StaffReader(InkMap ink, Staff staff, SheetSystem system, int offsetX, int offsetY)
    {
        private readonly double _s = staff.Spacing;
        private readonly List<Stem> _stems = [];
        private readonly List<VLine> _barLines = [];
        private InkMap _free = null!;
        private int _headerDots;
        private HashSet<(int X, int Y)> _rings = [];
        private HashSet<Blob> _words = [];

        private int U(double spaces) => (int)Math.Round(spaces * _s);

        private void Note(string kind, int left, int top, int right, int bottom) =>
            system.Found.Add((kind, left + offsetX, top + offsetY, right + offsetX, bottom + offsetY));

        public void Read()
        {
            RemoveStaffLines();
            // Whole shapes (a stem still joins its heads): the clef and time signatures are read from these.
            var whole = ink.Blobs().Where(b => b.Area >= 3).ToList();
            var (headerEnd, firstSignature) = Header(whole, staff.Left, firstBar: true);
            FindVerticalLines(headerEnd);

            // The shapes without stems and bar lines: heads, beams, flags, rests, dots and marks fall apart from each other.
            _free = ink.Clone();
            foreach (var line in _stems.Select(st => st.Line).Concat(_barLines))
                for (var x = line.Left; x <= line.Right; x++)
                    for (var y = line.Top; y <= line.Bottom; y++)
                        _free[x, y] = false;
            var blobs = _free.Blobs().Where(b => b.Area >= 3).ToList();

            var used = new HashSet<Blob>();
            FindHeads(blobs, used);
            if (_stems.RemoveAll(st => st.Heads.Count == 0) > 0)
            {
                // Lines without heads were strokes of rests or bar lines: take the shapes again with only the stems of notes removed,
                // so a quarter rest stays one shape.
                _free = ink.Clone();
                foreach (var line in _stems.Select(st => st.Line).Concat(_barLines))
                    for (var x = line.Left; x <= line.Right; x++)
                        for (var y = line.Top; y <= line.Bottom; y++)
                            _free[x, y] = false;
                var taken = used.SelectMany(b => b.Points).ToHashSet();
                blobs = _free.Blobs().Where(b => b.Area >= 3).ToList();
                used = blobs.Where(b => taken.Contains(b.Points[0])).ToHashSet();
            }
            _rings = blobs.Where(b => b.Width <= 0.9 * _s && b.Height <= 0.9 * _s && b.Holes(2) == 1).SelectMany(b => b.Points).ToHashSet();
            foreach (var stem in _stems)
                stem.Beams = CountBeams(stem);
            GroupBeams();

            var clusters = BarLineClusters();
            var events = _stems.Select(ToEvent).ToList();
            MarkGhosts(blobs, used);
            MarkDots(blobs, used);
            var signatures = new List<double>();
            var repeatDots = new List<Blob>();
            var rests = new List<SheetEvent>();
            var similes = new List<Blob>();
            var digits = new List<Blob>();
            var marks = new List<Blob>();
            // Words drawn above or below the staff (a tempo mark, a section label, an instruction) are not music.
            _words = Words(blobs.Where(b => !used.Contains(b)).ToList());
            used.UnionWith(_words);
            foreach (var blob in JoinAcrossLines(blobs.Where(b => !used.Contains(b) && b.Left > headerEnd).ToList()))
                Classify(blob, clusters, rests, similes, digits, marks, repeatDots);
            // A time signature after a bar line; shapes that hold a stem are notes.
            var shapes = whole.Where(b => !_stems.Any(st => st.Line.Left >= b.Left && st.Line.Right <= b.Right && st.Line.Top >= b.Top && st.Line.Bottom <= b.Bottom)).ToList();
            foreach (var cluster in clusters)
                if (Header(shapes, cluster.Right, firstBar: false) is (var end, true))
                {
                    signatures.Add(cluster.Right);
                    rests.RemoveAll(r => r.X > cluster.Right && r.X < end);
                }
            events.AddRange(rests);
            MarkTuplets(digits, events, blobs, used);
            MarkAccentsAndOpen(marks, blobs, events, used);

            // Bars between bar lines (the part before the first bar line starts after the clef and time signature).
            var edges = new List<double> { headerEnd };
            edges.AddRange(clusters.Select(c => (c.Left + c.Right) / 2.0));
            if (clusters.Count == 0 || clusters[^1].Right < staff.Right - U(1))
                edges.Add(staff.Right);
            for (var i = 0; i + 1 < edges.Count; i++)
            {
                var bar = new SheetBar { Left = edges[i] + offsetX, Right = edges[i + 1] + offsetX };
                bar.Events.AddRange(events.Where(e => e.X > edges[i] && e.X < edges[i + 1]).OrderBy(e => e.X));
                bar.Simile = bar.Events.Count == 0 && similes.Any(b => b.CenterX > edges[i] && b.CenterX < edges[i + 1]);
                bar.Signature = i == 0 ? firstSignature : signatures.Any(x => Math.Abs(x - edges[i]) < U(1));
                bar.RepeatStart = i == 0 && _headerDots >= 2 || repeatDots.Any(d => d.CenterX > edges[i] && d.CenterX < edges[i] + U(1.5));
                bar.RepeatEnd = repeatDots.Any(d => d.CenterX < edges[i + 1] && d.CenterX > edges[i + 1] - U(1.5));
                // A stretch without anything (e.g. after the final bar line) is not a bar.
                if (bar.Events.Count > 0 || bar.Simile || edges[i + 1] - edges[i] > U(3))
                    system.Bars.Add(bar);
            }
            foreach (var e in events)
                foreach (var h in e.Heads)
                    Note(h.Kind + (h.Ghost ? " ghost" : ""), (int)h.X - U(0.6), (int)h.Y - U(0.5), (int)h.X + U(0.6), (int)h.Y + U(0.5));
        }

        // Clears the staff lines where nothing crosses them (a crossing symbol makes the vertical run longer). Ledger lines stay: they
        // belong to their notehead, and clearing them would cut a thin x in two.
        private void RemoveStaffLines()
        {
            var maxRun = (int)Math.Ceiling(staff.Thickness) + 2;
            foreach (var line in staff.Lines)
                ClearLine(line, staff.Left - 2, staff.Right + 2, maxRun);
        }

        private void ClearLine(double centre, int from, int to, int maxRun)
        {
            var y0 = (int)Math.Round(centre);
            var reach = (int)Math.Ceiling(staff.Thickness / 2) + 1;
            var runs = new List<(int X, int Top, int Bottom)>();
            for (var x = from; x <= to; x++)
            {
                int? y = null;
                for (var d = 0; d <= reach && y is null; d++)
                    y = ink[x, y0 + d] ? y0 + d : ink[x, y0 - d] ? y0 - d : null;
                if (y is not { } row || ink.VerticalRun(x, row) is not { } run || run.Bottom - run.Top + 1 > maxRun)
                    continue;
                runs.Add((x, run.Top, run.Bottom));
            }
            foreach (var (x, top, bottom) in runs)
                for (var y = top; y <= bottom; y++)
                    ink[x, y] = false;
        }

        // Stems and bar lines: long thin vertical runs, merged across neighbouring columns.
        private void FindVerticalLines(double headerEnd)
        {
            var minLength = U(1.8);
            var segments = new List<(int X, int Top, int Bottom)>();
            for (var x = 0; x < ink.Width; x++)
                for (var y = 0; y < ink.Height; y++)
                {
                    if (!ink[x, y])
                        continue;
                    var start = y;
                    while (ink[x, y + 1])
                        y++;
                    if (y - start + 1 >= minLength)
                        segments.Add((x, start, y));
                }

            var lines = new List<VLine>();
            var open = new List<VLine>();
            foreach (var (x, top, bottom) in segments)
            {
                var match = open.FirstOrDefault(l => l.Right >= x - 1 && Overlap(l.Top, l.Bottom, top, bottom) >= 0.5 * Math.Min(l.Length, bottom - top + 1));
                if (match is not null)
                {
                    open.Remove(match);
                    open.Add(new VLine(match.Left, x, Math.Min(match.Top, top), Math.Max(match.Bottom, bottom), Math.Max(match.Longest, bottom - top + 1)));
                }
                else
                    open.Add(new VLine(x, x, top, bottom, bottom - top + 1));
                foreach (var done in open.Where(l => l.Right < x - 1).ToList())
                {
                    open.Remove(done);
                    lines.Add(done);
                }
            }
            lines.AddRange(open);

            foreach (var line in lines)
            {
                var width = line.Right - line.Left + 1;
                // A thin line across the staff is a bar line unless a notehead turns out to sit on it (a stem from the bottom space to
                // a beam on the top line).
                var spans = Math.Abs(line.Top - staff.Top) <= 0.5 * _s && Math.Abs(line.Bottom - staff.Bottom) <= 0.5 * _s;
                var thin = width <= Math.Max(3, 0.35 * _s);
                if (spans && width <= 0.9 * _s && line.Right > headerEnd)
                    _barLines.Add(line);
                if (thin && line.Length >= 2.2 * _s && line.Longest >= 0.85 * line.Length && line.Left > headerEnd)
                    _stems.Add(new Stem(line));
            }
        }

        private static int Overlap(int a0, int a1, int b0, int b1) => Math.Max(0, Math.Min(a1, b1) - Math.Max(a0, b0) + 1);

        // Where the notes start: after the clef and the time signature (after a bar line: after its time signature, if any).
        private (double End, bool Signature) Header(List<Blob> blobs, double from, bool firstBar)
        {
            var end = from;
            // At the start of a system: the clef and a repeat sign (upright bars and dots), one after the other.
            for (var grew = firstBar; grew;)
            {
                grew = false;
                foreach (var b in blobs.Where(b => b.Right > end && b.Left <= end + U(end == from ? 3 : 1.6) && b.Top >= staff.Top - 0.6 * _s && b.Bottom <= staff.Bottom + 0.6 * _s
                                                   && (b.Width <= 0.8 * _s && b.Height >= 1.5 * _s || IsDot(b) || IsClef(b))))
                {
                    end = b.Right;
                    grew = true;
                }
            }
            // A repeat sign at the start: its two dots.
            if (firstBar)
                _headerDots = blobs.Count(b => IsDot(b) && b.Left >= from && b.Right <= end);
            // A time signature: a number in the upper and one in the lower half, or both as one shape (they can touch through what is
            // left of the middle line). At the start of a system it follows the clef, which can be a tall shape of its own.
            var reach = firstBar ? Math.Max(end, from + U(4.5)) + U(2.5) : end + U(2.5);
            var glyphs = blobs.Where(b => b.Left > from - 1 && b.Left <= reach && b.Width <= 2.2 * _s
                                          && b.Height >= 1.2 * _s && b.Height <= 4.4 * _s && b.Top >= staff.Top - 0.5 * _s && b.Bottom <= staff.Bottom + 0.5 * _s).ToList();
            var upper = glyphs.Where(b => b.Bottom <= staff.Middle + 0.4 * _s).ToList();
            var lower = glyphs.Where(b => b.Top >= staff.Middle - 0.4 * _s).ToList();
            var found = false;
            foreach (var u in upper)
                foreach (var l in lower.Where(l => l.Left <= u.Right && u.Left <= l.Right))
                {
                    end = Math.Max(end, Math.Max(u.Right, l.Right));
                    found = true;
                    Note("time signature", Math.Min(u.Left, l.Left), u.Top, Math.Max(u.Right, l.Right), l.Bottom);
                }
            var tall = glyphs.Where(b => b.Height >= 3.4 * _s && b.Width >= 0.8 * _s && b.Fill >= 0.35).OrderBy(b => b.Left).ToList();
            foreach (var both in tall)
            {
                end = Math.Max(end, both.Right);
                // The leftmost tall shape of a system is its clef, unless something stands before it.
                if (!firstBar || both != tall[0] || blobs.Any(b => b.Right < both.Left && b.Left >= from - 1 && b.Height >= 1.5 * _s && b.Top >= staff.Top - 0.6 * _s
                                                                   && b.Bottom <= staff.Bottom + 0.6 * _s))
                {
                    found = true;
                    Note("time signature", both.Left, both.Top, both.Right, both.Bottom);
                }
            }
            if (firstBar && end == from)
                end = staff.Left + U(0.5);
            return (end, found);
        }

        // Noteheads: shapes beside a stem's head end. The head end is where a shape reaches past the end of the stem (a stem starts in
        // its notehead; beams and flags end flush with it).
        private void FindHeads(List<Blob> blobs, HashSet<Blob> used)
        {
            var reach = Math.Max(2, U(0.3));
            foreach (var stem in _stems)
            {
                var l = stem.Line;
                var beside = blobs.Where(b => b.Left <= l.Right + reach && b.Right >= l.Left - reach - U(1.6)
                                              && b.Right + 1 >= l.Left - reach && b.Left - 1 <= l.Right + reach
                                              && b.Bottom >= l.Top - U(0.8) && b.Top <= l.Bottom + U(0.8)).ToList();
                // A head straddles the stem's end; an accent or number beyond it does not touch it.
                var below = beside.Any(b => b.Top <= l.Bottom && b.Bottom > l.Bottom + 0.2 * _s && b.Width >= 0.5 * _s);
                var above = beside.Any(b => b.Bottom >= l.Top && b.Top < l.Top - 0.2 * _s && b.Width >= 0.5 * _s);
                stem.Up = below || !above;
                // A line across the staff with nothing at either end is a bar line (a rest or the next stem's head may stand beside it).
                if (!below && !above && _barLines.Contains(l))
                    continue;
                var beamEnd = stem.BeamEnd;
                var found = new List<(Blob Blob, List<SheetHead> Heads)>();
                foreach (var blob in JoinSplitHeads(beside, blobs, l))
                {
                    // Beams and flags touch the beam end; a beam also reaches the next stem.
                    var nearBeamEnd = stem.Up ? blob.Top <= beamEnd + U(0.3) : blob.Bottom >= beamEnd - U(0.3);
                    // A head is about as tall as wide (a ghost note's bracket is tall and thin); a ledger line makes an x wider.
                    if (nearBeamEnd || blob.Width < 0.6 * _s || blob.Width > 2.4 * _s || blob.Height < 0.4 * _s
                        || blob.Height <= 1.4 * _s && blob.Height > 1.35 * blob.Width)
                        continue;
                    if (_stems.Any(o => o != stem && (o.Line.Left > blob.Right ? o.Line.Left - blob.Right : blob.Left - o.Line.Right) <= reach
                                        && o.Line.Top <= blob.Bottom && o.Line.Bottom >= blob.Top))
                        continue;
                    // A stem reaches well past its heads to the beam end (a 16th beamlet there is no head; a quarter rest's spine is short).
                    var heads = HeadsIn(blob).Where(h => Math.Abs(h.Y - beamEnd) >= 2.3 * _s).ToList();
                    if (heads.Count > 0)
                        found.Add((blob, heads));
                }
                // Heads sit left of a stem going up and right of one going down; on the other side only next to one of them (a second).
                bool Regular(SheetHead h) => stem.Up ? h.X < l.X : h.X > l.X;
                var regular = found.SelectMany(f => f.Heads).Where(Regular).ToList();
                foreach (var (blob, heads) in found)
                {
                    var kept = heads.Where(h => Regular(h) || blob.Width >= 0.85 * _s && regular.Any(r => Math.Abs(r.StaffLine - h.StaffLine) <= 1)).ToList();
                    if (kept.Count == 0)
                        continue;
                    stem.Heads.AddRange(kept);
                    stem.HeadBlobs.Add(blob);
                    used.Add(blob);
                    used.UnionWith(blob.Parts);
                }
                if (stem.Heads.Count > 0)
                    Note(stem.Up ? "stem up" : "stem down", l.Left, l.Top, l.Right, l.Bottom);
            }

            // Beams and flags: what touches a note's stem away from its heads (beams fall apart into pieces between the stems).
            foreach (var blob in blobs.Where(b => !used.Contains(b)))
                if (_stems.Any(st => st.Heads.Count > 0 && Gap(st.Line, blob) <= reach && blob.Top <= st.Line.Bottom + 1 && blob.Bottom >= st.Line.Top - 1
                                     && (st.Up ? blob.Top <= st.BeamEnd + U(0.5) || blob.Top <= st.BeamEnd + U(3) && blob.Bottom <= st.Heads.Min(h => h.Y) - 0.6 * _s
                                               : blob.Bottom >= st.BeamEnd - U(0.5) || blob.Bottom >= st.BeamEnd - U(3) && blob.Top >= st.Heads.Max(h => h.Y) + 0.6 * _s)))
                    used.Add(blob);
        }

        // Letters of a word: three or more small shapes next to each other on one line, outside the staff. (A tuplet number stands
        // alone; the pieces of its bracket are much wider than letters.)
        private HashSet<Blob> Words(List<Blob> blobs)
        {
            var letters = blobs.Where(b => (b.Bottom < staff.Top - 0.2 * _s || b.Top > staff.Bottom + 0.2 * _s) && b.Width <= 1.5 * _s && b.Height <= 2 * _s)
                .OrderBy(b => b.Left).ToList();
            var words = new HashSet<Blob>();
            var seen = new HashSet<Blob>();
            foreach (var first in letters)
            {
                if (!seen.Add(first))
                    continue;
                var word = new List<Blob> { first };
                for (var grew = true; grew;)
                {
                    grew = false;
                    foreach (var next in letters.Where(b => !seen.Contains(b) && Math.Abs(b.Bottom - word[^1].Bottom) <= 0.6 * _s
                                                            && b.Left > word[^1].Left && b.Left - word[^1].Right <= 0.7 * _s).Take(1).ToList())
                    {
                        seen.Add(next);
                        word.Add(next);
                        grew = true;
                    }
                }
                if (word.Count >= 3)
                    words.UnionWith(word);
            }
            return words;
        }

        // A rest (or other mark) that a cleared staff line cut in two: pieces one above the other, the gap on a staff line.
        private List<Blob> JoinAcrossLines(List<Blob> blobs)
        {
            var result = new List<Blob>(blobs);
            var gap = staff.Thickness + 2;
            bool OnLine(double y) => staff.Lines.Any(l => Math.Abs(l - y) <= gap);
            for (var joined = true; joined;)
            {
                joined = false;
                foreach (var upper in result.ToList())
                {
                    var lower = result.FirstOrDefault(b => b != upper && b.Top > upper.Top + 0.3 * _s && b.Top - upper.Bottom >= -gap && b.Top - upper.Bottom <= gap + 1
                                                          && OnLine((upper.Bottom + b.Top) / 2.0)
                                                          && Math.Min(upper.Right, b.Right) - Math.Max(upper.Left, b.Left) + 1 >= 0.3 * Math.Min(upper.Width, b.Width)
                                                          && b.Bottom - upper.Top <= 4.2 * _s);
                    if (lower is null)
                        continue;
                    result.Remove(upper);
                    result.Remove(lower);
                    result.Add(new Blob(upper.Points.Concat(lower.Points)) { Parts = [.. upper.Parts.DefaultIfEmpty(upper), .. lower.Parts.DefaultIfEmpty(lower)] });
                    joined = true;
                    break;
                }
            }
            return result;
        }

        // An x on a staff line falls apart where the line is cleared (into halves or arms): small pieces near the stem that together
        // make a head-sized shape across a staff line become one shape again, if one of them touches the stem.
        private List<Blob> JoinSplitHeads(List<Blob> beside, List<Blob> blobs, VLine stem)
        {
            var gap = staff.Thickness + 2;
            var pieces = blobs.Where(b => b.Right >= stem.Left - 1.6 * _s && b.Left <= stem.Right + 1.6 * _s && b.Bottom >= stem.Top - 0.8 * _s
                                          && b.Top <= stem.Bottom + 0.8 * _s && b.Width <= 1.0 * _s && b.Height <= 1.2 * _s && !IsDot(b)).ToList();
            var groups = pieces.Select(p => new List<Blob> { p }).ToList();
            static int Distance(Blob a, Blob b) => Math.Max(Math.Max(a.Left - b.Right, b.Left - a.Right), Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
            for (var merged = true; merged;)
            {
                merged = false;
                for (var i = 0; i < groups.Count && !merged; i++)
                    for (var j = i + 1; j < groups.Count && !merged; j++)
                        if (groups[i].Any(a => groups[j].Any(b => Distance(a, b) <= Math.Max(gap, 0.35 * _s))))
                        {
                            groups[i].AddRange(groups[j]);
                            groups.RemoveAt(j);
                            merged = true;
                        }
            }
            var result = new List<Blob>(beside);
            foreach (var group in groups.Where(g => g.Count > 1 && g.Any(beside.Contains)))
            {
                var joined = new Blob(group.SelectMany(p => p.Points)) { Parts = group };
                if (joined.Width < 0.6 * _s || joined.Width > 1.7 * _s || joined.Height > 1.4 * _s || staff.Lines.All(l => Math.Abs(l - joined.CenterY) > 0.4 * _s))
                    continue;
                result.RemoveAll(group.Contains);
                result.Add(joined);
            }
            return result;
        }

        private static int Gap(VLine line, Blob blob) =>
            line.Left > blob.Right ? line.Left - blob.Right - 1 : blob.Left > line.Right ? blob.Left - line.Right - 1 : 0;

        // One notehead per staff position in a shape (heads a third apart can touch).
        private List<SheetHead> HeadsIn(Blob blob)
        {
            var heads = new List<SheetHead>();
            if (blob.Height <= 1.4 * _s)
            {
                if (KindOf(blob) is { } kind)
                    heads.Add(new SheetHead(staff.StaffLineAt(blob.CenterY), kind, false, blob.CenterX, blob.CenterY));
                return heads;
            }
            var first = staff.StaffLineAt(blob.Top + 0.45 * _s);
            var last = staff.StaffLineAt(blob.Bottom - 0.45 * _s);
            var scores = new Dictionary<int, (double Score, Blob Part)>();
            for (var p = first; p <= last; p++)
            {
                var y = staff.Y(p);
                var points = blob.Points.Where(q => Math.Abs(q.Y - y) <= 0.5 * _s).ToList();
                if (points.Count > 0)
                    scores[p] = (blob.Points.Count(q => Math.Abs(q.Y - y) <= 0.25 * _s) / (blob.Width * 0.5 * _s), new Blob(points)); // a head is widest in its middle
            }
            while (scores.Count > 0)
            {
                var (p, (score, part)) = scores.MaxBy(kv => kv.Value.Score);
                if (score < 0.3)
                    break;
                if (KindOf(part) is { } kind)
                    heads.Add(new SheetHead(p, kind, false, part.CenterX, staff.Y(p)));
                for (var q = p - 1; q <= p + 1; q++)
                    scores.Remove(q);
            }
            return heads;
        }

        private HeadKind? KindOf(Blob blob)
        {
            if (blob.Height > 1.6 * _s)
                return null;
            var map = blob.ToMap();
            // A filled head has no hole: a circle with a cross has ink in its middle, an open head (a ring) does not.
            if (blob.Holes(1) >= 1)
                return map.Count(map.Width / 2 - 1, map.Height / 2 - 1, map.Width / 2 + 2, map.Height / 2 + 2) >= 3 ? HeadKind.CircleCross : HeadKind.Open;
            int w = Math.Max(2, U(0.5)), h = Math.Max(2, U(0.35));
            for (var y = 0; y + h <= map.Height; y++)
                for (var x = 0; x + w <= map.Width; x++)
                    if (map.Count(x, y, x + w, y + h) >= 0.9 * w * h)
                        return IsDiamond(map) ? HeadKind.Diamond : HeadKind.Filled;
            return IsDiamond(map) && blob.Fill >= 0.4 ? HeadKind.Diamond : blob.Fill < 0.6 ? HeadKind.Cross : HeadKind.Filled;
        }

        // A diamond leaves all four corners of its box empty; a tilted oval head fills two of them.
        private static bool IsDiamond(InkMap map)
        {
            int w = Math.Max(1, map.Width / 4), h = Math.Max(1, map.Height / 4);
            return new[] { (1, 1), (map.Width - 1 - w, 1), (1, map.Height - 1 - h), (map.Width - 1 - w, map.Height - 1 - h) }
                .All(c => map.Fill(c.Item1, c.Item2, c.Item1 + w, c.Item2 + h) <= 0.25);
        }

        // Beams or flags at the stem's beam end: ink runs beside the stem, counted from the end towards the heads. A beam or flag
        // is not a small ring (an "o" under the beam).
        private int CountBeams(Stem stem)
        {
            var l = stem.Line;
            var nearest = stem.Heads.Min(h => Math.Abs(h.Y - stem.BeamEnd));
            // Up to the heads, short of a ghost note's brackets.
            var length = (int)Math.Min(2.6 * _s, nearest - 1.35 * _s);
            var minRun = Math.Max(2, U(0.15));
            var best = 0;
            foreach (var x in new[] { l.Right + Math.Max(2, U(0.3)), l.Left - Math.Max(2, U(0.3)) })
            {
                var runs = 0;
                int? start = null;
                for (var i = 0; i <= length + 1; i++)
                {
                    var y = stem.Up ? stem.BeamEnd + i : stem.BeamEnd - i;
                    var inked = i <= length && (ink[x, y] || i == 0 && ink[x, y + (stem.Up ? -1 : 1)]);
                    if (inked)
                    {
                        start ??= y;
                        continue;
                    }
                    if (start is { } from && Math.Abs(y - from) >= minRun && !IsRing(x, (from + y) / 2))
                        runs++;
                    start = null;
                }
                best = Math.Max(best, runs);
            }
            return best;
        }

        // A small ring (an "o" under the beam) is not a beam.
        private bool IsRing(int x, int y) => _rings.Contains((x, y)) || _rings.Contains((x, y + 1)) || _rings.Contains((x, y - 1));

        // Stems joined by a beam: the beam is ink all the way between their beam ends.
        private void GroupBeams()
        {
            var ordered = _stems.OrderBy(st => st.Line.X).ToList();
            var group = 0;
            for (var i = 0; i < ordered.Count; i++)
            {
                if (i == 0 || !Joined(ordered[i - 1], ordered[i]))
                    group++;
                ordered[i].Group = group;
            }
        }

        private bool Joined(Stem a, Stem b)
        {
            if (a.Up != b.Up || a.Beams == 0 || b.Beams == 0)
                return false;
            var inward = a.Up ? 1 : -1;
            double ya = a.BeamEnd + inward * 0.2 * _s, yb = b.BeamEnd + inward * 0.2 * _s;
            int x0 = a.Line.Right + 1, x1 = b.Line.Left - 1;
            if (x1 <= x0)
                return true;
            var hits = 0;
            var steps = Math.Max(4, x1 - x0);
            var reach = Math.Max(1, U(0.25));
            for (var i = 0; i <= steps; i++)
            {
                var x = x0 + (x1 - x0) * i / steps;
                var y = (int)Math.Round(ya + (yb - ya) * i / steps);
                if (ink.Count(x, y - reach, x + 1, y + reach + 1) > 0)
                    hits++;
            }
            return hits >= 0.92 * (steps + 1);
        }

        private List<(int Left, int Right)> BarLineClusters()
        {
            var clusters = new List<(int Left, int Right)>();
            // The clef and time signature have vertical strokes too: nothing before the first note is a bar line.
            var firstNote = _stems.Select(st => st.Line.Left - 0.8 * _s).DefaultIfEmpty(double.MaxValue).Min();
            var headerLimit = Math.Min(firstNote, staff.Left + 6 * _s);
            foreach (var line in _barLines.Where(b => !_stems.Any(st => st.Line == b) && b.Right > headerLimit).OrderBy(b => b.Left))
            {
                Note("bar line", line.Left, line.Top, line.Right, line.Bottom);
                if (clusters.Count > 0 && line.Left - clusters[^1].Right <= 1.5 * _s)
                    clusters[^1] = (clusters[^1].Left, line.Right);
                else
                    clusters.Add((line.Left, line.Right));
            }
            return clusters;
        }

        private SheetEvent ToEvent(Stem stem)
        {
            var value = stem.Beams > 0 ? Core.Music.Ticks.PerQuarter >> stem.Beams
                : stem.Heads.Any(h => h.Kind == HeadKind.Open) ? 2 * Core.Music.Ticks.PerQuarter : Core.Music.Ticks.PerQuarter;
            stem.Event = new SheetEvent { X = stem.Line.X, Up = stem.Up, Heads = stem.Heads, Value = value };
            return stem.Event;
        }

        // Brackets around a head: a ghost note.
        private void MarkGhosts(List<Blob> blobs, HashSet<Blob> used)
        {
            var brackets = blobs.Where(b => !used.Contains(b) && b.Height >= 0.85 * _s && b.Height <= 2.4 * _s && b.Width >= 0.2 * _s && b.Height >= 2 * b.Width && b.Width <= 0.8 * _s && b.Fill <= 0.6).ToList();
            foreach (var stem in _stems)
                for (var i = 0; i < stem.Heads.Count; i++)
                {
                    var head = stem.Heads[i];
                    var blob = stem.HeadBlobs.FirstOrDefault(b => head.X >= b.Left && head.X <= b.Right && head.Y >= b.Top - 1 && head.Y <= b.Bottom + 1);
                    if (blob is null)
                        continue;
                    var left = brackets.FirstOrDefault(b => b.CenterX < head.X - 0.3 * _s && b.CenterX > head.X - 1.6 * _s && Math.Abs(b.CenterY - head.Y) <= (b.Height >= 1.1 * _s ? 0.6 : 0.3) * _s);
                    var right = brackets.FirstOrDefault(b => b.CenterX > head.X + 0.3 * _s && b.CenterX < Math.Max(head.X, stem.Line.Right) + 1.4 * _s
                                                             && Math.Abs(b.CenterY - head.Y) <= (b.Height >= 1.1 * _s ? 0.6 : 0.3) * _s);
                    if (left is null && right is null)
                        continue;
                    stem.Heads[i] = head with { Ghost = true };
                    foreach (var b in new[] { left, right }.OfType<Blob>())
                        used.Add(b);
                }
        }

        // An augmentation dot: a small round dot to the right of a head.
        private void MarkDots(List<Blob> blobs, HashSet<Blob> used)
        {
            foreach (var dot in blobs.Where(b => !used.Contains(b) && IsDot(b)))
            {
                var stem = _stems.Where(st => st.Heads.Any(h => dot.Left > h.X + 0.5 * _s && dot.Left < Math.Max(h.X, st.Line.Right) + 1.6 * _s && Math.Abs(dot.CenterY - h.Y) <= 0.8 * _s))
                    .MinBy(st => dot.Left - st.Line.Right);
                if (stem?.Event is null || stem.Event.Dotted)
                    continue;
                stem.Event.Dotted = true;
                used.Add(dot);
                Note("dot", dot.Left, dot.Top, dot.Right, dot.Bottom);
            }
        }

        // A clef drawn as one shape (a hollow box, two bars joined): centred on the middle line, narrow, and not a time signature's solid
        // digits.
        private bool IsClef(Blob b) => b.Width <= 1.3 * _s && b.Height >= 1.5 * _s && b.Height <= 4.4 * _s && Math.Abs(b.CenterY - staff.Middle) <= 0.6 * _s
                                       && b.Fill < 0.35;

        private bool IsDot(Blob b) => b.Width >= 0.25 * _s && b.Width <= 0.65 * _s && b.Height >= 0.25 * _s && b.Height <= 0.65 * _s
                                      && Math.Abs(b.Width - b.Height) <= 0.15 * _s + 1 && b.Fill >= 0.5;

        private void Classify(Blob b, List<(int Left, int Right)> clusters, List<SheetEvent> rests, List<Blob> similes, List<Blob> digits, List<Blob> marks,
            List<Blob> repeatDots)
        {
            // Marks belong to the staff: further away is text or another part of the page.
            if (b.CenterY < staff.Top - 5 * _s || b.CenterY > staff.Bottom + 5 * _s)
                return;
            var inStaff = b.CenterY > staff.Top - 0.5 * _s && b.CenterY < staff.Bottom + 0.5 * _s;
            var nearBar = clusters.Any(c => b.Right >= c.Left - 1.3 * _s && b.Left <= c.Right + 1.3 * _s);
            if (IsDot(b))
            {
                var space = (b.CenterY - staff.Top) / _s;
                if (nearBar && (Math.Abs(space - 1.5) <= 0.35 || Math.Abs(space - 2.5) <= 0.35))
                {
                    repeatDots.Add(b);
                    Note("repeat dot", b.Left, b.Top, b.Right, b.Bottom);
                }
                return;
            }
            if (!inStaff)
            {
                if (b.Height >= 0.6 * _s && b.Height <= 2.0 * _s && b.Width >= 0.3 * _s && b.Width <= 1.4 * _s && b.Height >= 1.1 * b.Width && b.Holes(2) == 0)
                    digits.Add(b);
                else if (b.Width <= 2.4 * _s && b.Height <= 1.5 * _s && b.Width >= 0.35 * _s)
                    marks.Add(b);
                return;
            }
            if (nearBar && b.Height < 1.2 * _s)
                return;
            // Whole and half rests: a block on the second or third line.
            if (b.Height <= 0.8 * _s && b.Width >= 0.7 * _s && b.Width <= 2.0 * _s && b.Fill >= 0.7)
            {
                var whole = b.CenterY < staff.Middle - 0.25 * _s;
                rests.Add(new SheetEvent { X = b.CenterX, Rest = true, Up = true, Value = whole ? 0 : 2 * Core.Music.Ticks.PerQuarter });
                Note(whole ? "whole rest" : "half rest", b.Left, b.Top, b.Right, b.Bottom);
                return;
            }
            if (b.Width >= 1.5 * _s && b.Height >= 1.2 * _s && b.Height <= 2.6 * _s && b.Width <= 3.5 * _s && Math.Abs(b.CenterY - staff.Middle) <= 0.7 * _s)
            {
                similes.Add(b);
                Note("simile", b.Left, b.Top, b.Right, b.Bottom);
                return;
            }
            if (b.Height >= 1.0 * _s && b.Height <= 4.2 * _s && b.Width >= 0.4 * _s && b.Width <= 1.8 * _s)
            {
                var value = RestValue(b);
                rests.Add(new SheetEvent { X = b.CenterX, Rest = true, Up = b.CenterY <= staff.Middle + 0.5 * _s, Value = value });
                Note($"rest {value}", b.Left, b.Top, b.Right, b.Bottom);
                return;
            }
            if (b.Width >= 0.35 * _s && b.Width <= 2.4 * _s && b.Height <= 1.5 * _s)
                marks.Add(b);
        }

        // A flagged rest ends in a thin stroke and has one wide part per flag above it; a quarter rest is a tall zigzag that stays wide.
        private long RestValue(Blob b)
        {
            var widths = new int[b.Height];
            foreach (var group in b.Points.GroupBy(p => p.Y))
                widths[group.Key - b.Top] = group.Max(p => p.X) - group.Min(p => p.X) + 1;
            var thin = 0.4 * _s;
            var lower = widths.Skip((int)(b.Height * 0.6)).ToList();
            var lowerThin = lower.Count(w => w <= thin) / (double)Math.Max(1, lower.Count);
            if (lowerThin < 0.6)
                return b.Height >= 2.2 * _s ? Core.Music.Ticks.PerQuarter : Core.Music.Ticks.PerQuarter / 2;
            var flags = 0;
            var run = 0;
            foreach (var w in widths.Append(0))
            {
                if (w > thin)
                    run++;
                else
                {
                    if (run >= 0.15 * _s)
                        flags++;
                    run = 0;
                }
            }
            return flags switch
            {
                >= 3 => Core.Music.Ticks.PerQuarter / 8,
                2 => Core.Music.Ticks.PerQuarter / 4,
                _ => Core.Music.Ticks.PerQuarter / 2,
            };
        }

        // A tuplet number: the notes and rests under its bracket, or else the beamed group it stands over, are triplets.
        private void MarkTuplets(List<Blob> digits, List<SheetEvent> events, List<Blob> blobs, HashSet<Blob> used)
        {
            foreach (var digit in digits)
            {
                var lines = blobs.Where(b => !used.Contains(b) && b.Height <= 1.0 * _s && b.Width >= 1.0 * _s && Math.Abs(b.CenterY - digit.CenterY) <= 1.0 * _s).ToList();
                var left = lines.FirstOrDefault(b => b.Right <= digit.Left + 2 && b.Right >= digit.Left - 1.5 * _s);
                var right = lines.FirstOrDefault(b => b.Left >= digit.Right - 2 && b.Left <= digit.Right + 1.5 * _s);
                double from, to;
                if (left is not null && right is not null)
                {
                    (from, to) = (left.Left - 0.3 * _s, right.Right + 0.3 * _s);
                    used.Add(left);
                    used.Add(right);
                }
                else
                {
                    // Over the middle of its group, near the beam (a bar number stands before the group's first note).
                    var group = _stems.Where(st => st.Beams > 0).GroupBy(st => st.Group)
                        .Where(g => g.Count() > 1 && g.Min(st => st.Line.X) < digit.CenterX && g.Max(st => st.Line.X) > digit.CenterX
                                    && g.Min(st => Math.Abs(st.BeamEnd - digit.CenterY)) <= 2.5 * _s)
                        .MinBy(g => g.Min(st => Math.Abs(st.BeamEnd - digit.CenterY)));
                    if (group is null)
                        continue;
                    (from, to) = (group.Min(st => st.Line.Left) - 0.3 * _s, group.Max(st => st.Line.Right) + 0.3 * _s);
                }
                used.Add(digit);
                Note("tuplet", digit.Left, digit.Top, digit.Right, digit.Bottom);
                foreach (var e in events.Where(e => e.X >= from && e.X <= to))
                    e.Triplet = true;
            }
        }

        // An accent (">") belongs to the nearest chord; an "o" (a small ring, also where it touches the beam) opens the hi-hat below it.
        private void MarkAccentsAndOpen(List<Blob> marks, List<Blob> blobs, List<SheetEvent> events, HashSet<Blob> used)
        {
            var chords = events.Where(e => !e.Rest).ToList();
            SheetEvent? Nearest(double x) => chords.MinBy(e => Math.Abs(e.Heads.Average(h => h.X) - x)) is { } c
                                             && Math.Abs(c.Heads.Average(h => h.X) - x) <= 1.4 * _s ? c : null;
            foreach (var blob in blobs.Where(b => b.Height <= 3 * _s && !_words.Contains(b)))
                foreach (var ring in blob.HoleBoxes(1))
                {
                    var (cx, cy, w, h) = ring;
                    // Round, above the staff (not a tempo mark further up).
                    if (w < 0.12 * _s || w > 0.7 * _s || h < 0.12 * _s || h > 0.7 * _s || Math.Abs(w - h) > 0.25 * _s + 1
                        || cy > staff.Top + 0.5 * _s || cy < staff.Top - 6 * _s)
                        continue;
                    // Not inside a notehead (a circled x, an open head).
                    if (chords.Any(e => e.Heads.Any(hd => Math.Abs(hd.X - cx) <= 0.8 * _s && Math.Abs(hd.Y - cy) <= 0.6 * _s)))
                        continue;
                    // Right above the chord's stem (a bar number stands before it).
                    if (Nearest(cx) is { } chord && chord.Heads.Min(hd => hd.Y) > cy && Math.Abs(chord.X - cx) <= 0.8 * _s)
                    {
                        chord.Open = true;
                        Note("open", (int)(cx - w), (int)(cy - h), (int)(cx + w), (int)(cy + h));
                    }
                }
            foreach (var mark in marks.Where(m => !used.Contains(m)))
            {
                // A wedge: wider than tall, thin strokes, no hole.
                if (mark.Width < 1.05 * mark.Height || mark.Width < 0.5 * _s || mark.Fill > 0.6 || mark.Holes(2) > 0 || Nearest(mark.CenterX) is not { } chord)
                    continue;
                chord.Accent = true;
                Note("accent", mark.Left, mark.Top, mark.Right, mark.Bottom);
            }
        }
    }
}
