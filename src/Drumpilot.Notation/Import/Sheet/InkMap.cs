using Drumpilot.Notation.Import.Pdf;

namespace Drumpilot.Notation.Import.Sheet;

/// <summary>A black-and-white image of a sheet (#73): ink or paper per pixel, with fast box counts and connected shapes.</summary>
internal sealed class InkMap
{
    /// <summary>Grey values below this are ink: anti-aliased staff lines of embedded pictures render as light grey.</summary>
    public const int Threshold = 190;

    private readonly bool[] _ink;
    private int[]? _sum;

    public InkMap(int width, int height, bool[]? ink = null)
    {
        Width = width;
        Height = height;
        _ink = ink ?? new bool[width * height];
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>The part [x, x + width) × [y, y + height) of a greyscale page.</summary>
    public static InkMap From(GreyBitmap page, int x, int y, int width, int height)
    {
        var map = new InkMap(width, height);
        for (var row = 0; row < height; row++)
        {
            var py = y + row;
            if (py < 0 || py >= page.Height)
                continue;
            for (var col = 0; col < width; col++)
            {
                var px = x + col;
                if (px >= 0 && px < page.Width && page.Pixels[py * page.Width + px] < Threshold)
                    map._ink[row * width + col] = true;
            }
        }
        return map;
    }

    public static InkMap From(GreyBitmap page) => From(page, 0, 0, page.Width, page.Height);

    public bool this[int x, int y]
    {
        get => (uint)x < (uint)Width && (uint)y < (uint)Height && _ink[y * Width + x];
        set
        {
            if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
                return;
            _ink[y * Width + x] = value;
            _sum = null;
        }
    }

    public InkMap Clone() => new(Width, Height, (bool[])_ink.Clone());

    /// <summary>Ink pixels in [x0, x1) × [y0, y1), clipped to the image.</summary>
    public int Count(int x0, int y0, int x1, int y1)
    {
        x0 = Math.Clamp(x0, 0, Width);
        x1 = Math.Clamp(x1, 0, Width);
        y0 = Math.Clamp(y0, 0, Height);
        y1 = Math.Clamp(y1, 0, Height);
        if (x1 <= x0 || y1 <= y0)
            return 0;
        var sum = Sums();
        var w = Width + 1;
        return sum[y1 * w + x1] - sum[y0 * w + x1] - sum[y1 * w + x0] + sum[y0 * w + x0];
    }

    /// <summary>The share of ink in [x0, x1) × [y0, y1) (0 for an empty box).</summary>
    public double Fill(int x0, int y0, int x1, int y1)
    {
        var area = (double)(x1 - x0) * (y1 - y0);
        return area <= 0 ? 0 : Count(x0, y0, x1, y1) / area;
    }

    /// <summary>The ink run through (x, y) along the column: its first and last row, or null on paper.</summary>
    public (int Top, int Bottom)? VerticalRun(int x, int y)
    {
        if (!this[x, y])
            return null;
        int top = y, bottom = y;
        while (this[x, top - 1])
            top--;
        while (this[x, bottom + 1])
            bottom++;
        return (top, bottom);
    }

    /// <summary>The ink run through (x, y) along the row, or null on paper.</summary>
    public (int Left, int Right)? HorizontalRun(int x, int y)
    {
        if (!this[x, y])
            return null;
        int left = x, right = x;
        while (this[left - 1, y])
            left--;
        while (this[right + 1, y])
            right++;
        return (left, right);
    }

    /// <summary>The connected shapes (8-neighbourhood).</summary>
    public List<Blob> Blobs()
    {
        var seen = new bool[_ink.Length];
        var blobs = new List<Blob>();
        var stack = new Stack<int>();
        for (var start = 0; start < _ink.Length; start++)
        {
            if (!_ink[start] || seen[start])
                continue;
            var pixels = new List<int>();
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                pixels.Add(i);
                int x = i % Width, y = i / Width;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if ((uint)nx >= (uint)Width || (uint)ny >= (uint)Height)
                            continue;
                        var n = ny * Width + nx;
                        if (_ink[n] && !seen[n])
                        {
                            seen[n] = true;
                            stack.Push(n);
                        }
                    }
            }
            blobs.Add(new Blob(pixels, Width));
        }
        return blobs;
    }

    private int[] Sums()
    {
        if (_sum is { } cached)
            return cached;
        var w = Width + 1;
        var sum = new int[w * (Height + 1)];
        for (var y = 0; y < Height; y++)
        {
            var row = 0;
            for (var x = 0; x < Width; x++)
            {
                if (_ink[y * Width + x])
                    row++;
                sum[(y + 1) * w + x + 1] = sum[y * w + x + 1] + row;
            }
        }
        return _sum = sum;
    }
}

/// <summary>A connected shape of ink: its pixels and bounding box (inclusive).</summary>
internal sealed class Blob
{
    public Blob(List<int> pixels, int width)
    {
        Points = pixels.Select(i => (i % width, i / width)).ToList();
        Left = Points.Min(p => p.X);
        Right = Points.Max(p => p.X);
        Top = Points.Min(p => p.Y);
        Bottom = Points.Max(p => p.Y);
    }

    public Blob(IEnumerable<(int X, int Y)> points)
    {
        Points = points.ToList();
        Left = Points.Min(p => p.X);
        Right = Points.Max(p => p.X);
        Top = Points.Min(p => p.Y);
        Bottom = Points.Max(p => p.Y);
    }

    /// <summary>The shapes this one was joined from (a notehead cut in two by a staff line), or none.</summary>
    public IReadOnlyList<Blob> Parts { get; init; } = [];

    public List<(int X, int Y)> Points { get; }
    public int Left { get; }
    public int Right { get; }
    public int Top { get; }
    public int Bottom { get; }
    public int Width => Right - Left + 1;
    public int Height => Bottom - Top + 1;
    public int Area => Points.Count;
    public double CenterX => (Left + Right) / 2.0;
    public double CenterY => (Top + Bottom) / 2.0;

    /// <summary>The share of the bounding box that is ink.</summary>
    public double Fill => Area / (double)(Width * Height);

    /// <summary>The shape as its own image, with a one-pixel margin.</summary>
    public InkMap ToMap()
    {
        var map = new InkMap(Width + 2, Height + 2);
        foreach (var (x, y) in Points)
            map[x - Left + 1, y - Top + 1] = true;
        return map;
    }

    /// <summary>Enclosed areas of paper of at least <paramref name="minArea"/> pixels (an "o" has one, a circled x four).</summary>
    public int Holes(int minArea) => HoleBoxes(minArea).Count;

    /// <summary>The enclosed areas of paper: centre and size, in the coordinates of the page part the shape was found in.</summary>
    public List<(double X, double Y, int Width, int Height)> HoleBoxes(int minArea)
    {
        var map = ToMap();
        int w = map.Width, h = map.Height;
        var seen = new bool[w * h];
        var holes = new List<(double X, double Y, int Width, int Height)>();
        var stack = new Stack<int>();
        for (var start = 0; start < w * h; start++)
        {
            if (seen[start] || map[start % w, start / w])
                continue;
            var size = 0;
            var open = false;
            int left = int.MaxValue, right = -1, top = int.MaxValue, bottom = -1;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                size++;
                int x = i % w, y = i / w;
                (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
                    open = true;
                foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                {
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                        continue;
                    var n = ny * w + nx;
                    if (!seen[n] && !map[nx, ny])
                    {
                        seen[n] = true;
                        stack.Push(n);
                    }
                }
            }
            if (!open && size >= minArea)
                holes.Add(((left + right) / 2.0 + Left - 1, (top + bottom) / 2.0 + Top - 1, right - left + 1, bottom - top + 1));
        }
        return holes;
    }

    public override string ToString() => $"({Left},{Top}) {Width}×{Height} fill {Fill:F2}";
}
