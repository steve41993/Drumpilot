using Drumpilot.Core.Music;
using Drumpilot.Notation.Import.Pdf;

namespace Drumpilot.Notation.Tests;

/// <summary>
/// A song drawn as a sheet, for reading it back (#73): Drumpilot's own notation (alphaTab's tiles plus the accents and hi-hat
/// symbols it draws itself, as the PDF export does) on a white page.
/// </summary>
internal static class SheetImages
{
    public static GreyBitmap Draw(Song song, double scale = 1.5, int barsPerRow = 4)
    {
        var layout = NotationRenderer.Render(song, new NotationOptions(1100 * scale, scale, BarsPerRow: barsPerRow, Print: true));
        int width = (int)Math.Ceiling(layout.Width) + 40, height = (int)Math.Ceiling(layout.Height) + 40;
        var pixels = Enumerable.Repeat((byte)255, width * height).ToArray();
        foreach (var tile in layout.Partials)
        {
            var sx = tile.Bounds.Width / tile.PixelWidth;
            var sy = tile.Bounds.Height / tile.PixelHeight;
            for (var py = 0; py < tile.PixelHeight; py++)
                for (var px = 0; px < tile.PixelWidth; px++)
                {
                    var i = (py * tile.PixelWidth + px) * 4;
                    if (i + 3 >= tile.Bgra.Length || tile.Bgra[i + 3] == 0)
                        continue;
                    // Premultiplied over white.
                    var a = tile.Bgra[i + 3];
                    var grey = (tile.Bgra[i] * 29 + tile.Bgra[i + 1] * 150 + tile.Bgra[i + 2] * 77 >> 8) + 255 - a;
                    var x = (int)(tile.Bounds.X + px * sx) + 20;
                    var y = (int)(tile.Bounds.Y + py * sy) + 20;
                    if (x >= 0 && y >= 0 && x < width && y < height)
                        pixels[y * width + x] = (byte)Math.Clamp(Math.Min(pixels[y * width + x], grey), 0, 255);
                }
        }
        foreach (var a in layout.Annotations)
        {
            double x = a.X + 20, y = a.Y + 20, size = a.Size;
            switch (a.Kind)
            {
                case AnnotationKind.Accent:
                    double w = 0.65 * size, h = 0.4 * size, r = 0.08 * size;
                    Line(pixels, width, height, x - w, y - h, x + w, y, r);
                    Line(pixels, width, height, x + w, y, x - w, y + h, r);
                    break;
                case AnnotationKind.HiHatOpen:
                    Ring(pixels, width, height, x, y, 0.22 * size, 0.05 * size);
                    break;
                case AnnotationKind.HiHatClose:
                    Line(pixels, width, height, x - 0.25 * size, y, x + 0.25 * size, y, 0.04 * size);
                    Line(pixels, width, height, x, y - 0.25 * size, x, y + 0.25 * size, 0.04 * size);
                    break;
            }
        }
        return new GreyBitmap(width, height, pixels);
    }

    private static void Line(byte[] pixels, int width, int height, double x0, double y0, double x1, double y1, double radius)
    {
        for (var y = (int)(Math.Min(y0, y1) - radius - 1); y <= Math.Max(y0, y1) + radius + 1; y++)
            for (var x = (int)(Math.Min(x0, x1) - radius - 1); x <= Math.Max(x0, x1) + radius + 1; x++)
            {
                if (x < 0 || y < 0 || x >= width || y >= height)
                    continue;
                double dx = x1 - x0, dy = y1 - y0;
                var t = Math.Clamp(((x - x0) * dx + (y - y0) * dy) / (dx * dx + dy * dy), 0, 1);
                if (Math.Sqrt(Math.Pow(x - (x0 + t * dx), 2) + Math.Pow(y - (y0 + t * dy), 2)) <= radius + 0.5)
                    pixels[y * width + x] = 0;
            }
    }

    private static void Ring(byte[] pixels, int width, int height, double cx, double cy, double radius, double thickness)
    {
        for (var y = (int)(cy - radius - thickness - 1); y <= cy + radius + thickness + 1; y++)
            for (var x = (int)(cx - radius - thickness - 1); x <= cx + radius + thickness + 1; x++)
                if (x >= 0 && y >= 0 && x < width && y < height && Math.Abs(Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius) <= thickness + 0.5)
                    pixels[y * width + x] = 0;
    }
}
