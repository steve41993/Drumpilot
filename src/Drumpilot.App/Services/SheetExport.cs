using System.Globalization;
using Drumpilot.Core.Music;
using Drumpilot.Notation;
using SkiaSharp;

namespace Drumpilot.App.Services;

/// <summary>A paper size in PDF points (1/72 inch).</summary>
public sealed record PaperSize(string Name, float Width, float Height)
{
    public static PaperSize A4 { get; } = new("A4", 595.28f, 841.89f);
    public static PaperSize Letter { get; } = new("Letter", 612f, 792f);

    /// <summary>Letter where it is the custom (the United States and the countries that do not use the metric system), A4 elsewhere.</summary>
    public static PaperSize ForRegion(RegionInfo region) => region.IsMetric ? A4 : Letter;
}

/// <summary>
/// The notation of a song as printable pages (#178): the title and artist at the top of the first page, the notation laid out for
/// the page width as in the play view's page mode, but black on white and without feedback colours, and the page numbers below.
/// Pages break between systems. Through Skia's PDF backend: the texts (title, page numbers, sticking, hi-hat "o" / "+") are
/// vectors, the notation is alphaTab's image at 300 dpi, which prints sharply. (Vector notation would need alphaTab's SVG output and
/// an SVG renderer with its music font, more parts for the same print.)
/// </summary>
public static class SheetExport
{
    public const float Dpi = 300;
    private const float PointsPerInch = 72, ScreenDpi = 96;
    private const float Margin = 42.5f; // 15 mm
    private const float HeaderHeight = 64, FooterHeight = 24;

    /// <summary>A song's sheet music: its pages, for a PDF or a preview.</summary>
    public sealed class Sheet
    {
        internal Sheet(Song song, NotationLayout layout, PaperSize paper, IReadOnlyList<(float Top, float Bottom)> bands, IReadOnlyList<List<int>> pages)
        {
            Song = song;
            Layout = layout;
            Paper = paper;
            Bands = bands;
            Pages = pages;
        }

        public Song Song { get; }
        public NotationLayout Layout { get; }
        public PaperSize Paper { get; }
        internal IReadOnlyList<(float Top, float Bottom)> Bands { get; }

        /// <summary>The systems (bands) on each page.</summary>
        internal IReadOnlyList<List<int>> Pages { get; }

        public int PageCount => Pages.Count;
    }

    // Layout pixels (alphaTab at 300 dpi) to PDF points.
    private const float PointsPerPixel = PointsPerInch / Dpi;

    public static Sheet Layout(Song song, PaperSize paper, StickingPlacement sticking)
    {
        var contentPoints = paper.Width - 2 * Margin;
        var scale = Dpi / ScreenDpi; // the screen's notation size, drawn with 300 dpi worth of pixels
        var layout = NotationRenderer.Render(song, new NotationOptions(contentPoints / PointsPerInch * Dpi, scale, Sticking: sticking, Print: true));

        // A band is a system with the space above it (tempo, sections) and below it (sticking), up to the next system.
        var systems = layout.Systems is { Count: > 0 } s ? s.OrderBy(r => r.Y).ToList() : [new LayoutRect(0, 0, layout.Width, layout.Height)];
        var bands = new List<(float, float)>();
        for (var i = 0; i < systems.Count; i++)
        {
            var top = i == 0 ? 0 : (float)systems[i].Y;
            var bottom = i + 1 < systems.Count ? (float)systems[i + 1].Y : (float)Math.Max(layout.Height, systems[i].Bottom);
            bands.Add((top, bottom));
        }

        // Fill the pages: as many whole bands as fit (a band taller than a page gets one of its own).
        var pages = new List<List<int>>();
        var current = new List<int>();
        var room = Room(paper, first: true);
        foreach (var (band, index) in bands.Select((b, i) => (b, i)))
        {
            var height = (band.Item2 - band.Item1) * PointsPerPixel;
            if (current.Count > 0 && height > room)
            {
                pages.Add(current);
                current = [];
                room = Room(paper, first: false);
            }
            current.Add(index);
            room -= height;
        }
        if (current.Count > 0 || pages.Count == 0)
            pages.Add(current);
        return new Sheet(song, layout, paper, bands, pages);
    }

    private static float Room(PaperSize paper, bool first) => paper.Height - 2 * Margin - FooterHeight - (first ? HeaderHeight : 0);

    /// <summary>The sheet as a PDF document.</summary>
    public static byte[] Pdf(Sheet sheet)
    {
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata
        {
            Title = sheet.Song.Metadata.Title,
            Author = sheet.Song.Metadata.Artist ?? "",
            Creator = "Drumpilot",
            Producer = "Drumpilot",
            RasterDpi = Dpi,
        }))
        {
            for (var page = 0; page < sheet.PageCount; page++)
            {
                var canvas = document.BeginPage(sheet.Paper.Width, sheet.Paper.Height);
                DrawPage(canvas, sheet, page);
                document.EndPage();
            }
            document.Close();
        }
        return stream.ToArray();
    }

    /// <summary>A page as a PNG at the given resolution, e.g. for a preview or a check.</summary>
    public static byte[] Png(Sheet sheet, int page, float dpi = 100)
    {
        var factor = dpi / PointsPerInch;
        using var surface = SKSurface.Create(new SKImageInfo((int)Math.Ceiling(sheet.Paper.Width * factor), (int)Math.Ceiling(sheet.Paper.Height * factor)));
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale(factor);
        DrawPage(surface.Canvas, sheet, page);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void DrawPage(SKCanvas canvas, Sheet sheet, int page)
    {
        var paper = sheet.Paper;
        using var white = new SKPaint { Color = SKColors.White };
        canvas.DrawRect(0, 0, paper.Width, paper.Height, white);
        var y = Margin;
        if (page == 0)
        {
            using var titleFont = new SKFont(Typeface("Segoe UI", SKFontStyle.Bold), 18);
            using var artistFont = new SKFont(Typeface("Segoe UI", SKFontStyle.Normal), 11);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var grey = new SKPaint { Color = new SKColor(90, 90, 90), IsAntialias = true };
            canvas.DrawText(sheet.Song.Metadata.Title, paper.Width / 2, y + 20, SKTextAlign.Center, titleFont, ink);
            if (!string.IsNullOrWhiteSpace(sheet.Song.Metadata.Artist))
                canvas.DrawText(sheet.Song.Metadata.Artist, paper.Width / 2, y + 38, SKTextAlign.Center, artistFont, grey);
            y += HeaderHeight;
        }

        foreach (var index in sheet.Pages[page])
        {
            var (top, bottom) = sheet.Bands[index];
            var height = (bottom - top) * PointsPerPixel;
            canvas.Save();
            canvas.ClipRect(new SKRect(Margin, y, paper.Width - Margin, y + height));
            canvas.Translate(Margin, y);
            canvas.Scale(PointsPerPixel);
            canvas.Translate(0, -top);
            DrawNotation(canvas, sheet.Layout, top, bottom);
            canvas.Restore();
            y += height;
        }

        using var footerFont = new SKFont(Typeface("Segoe UI", SKFontStyle.Normal), 9);
        using var footerInk = new SKPaint { Color = new SKColor(110, 110, 110), IsAntialias = true };
        var footer = sheet.PageCount > 1
            ? $"{sheet.Song.Metadata.Title} · {page + 1} / {sheet.PageCount}"
            : sheet.Song.Metadata.Title;
        canvas.DrawText(footer, paper.Width / 2, paper.Height - Margin + 6, SKTextAlign.Center, footerFont, footerInk);
    }

    // alphaTab's tiles and Drumpilot's own symbols (accents, hi-hat o / +, sticking) of one band, in layout pixels.
    private static void DrawNotation(SKCanvas canvas, NotationLayout layout, float top, float bottom)
    {
        using var image = new SKPaint { IsAntialias = true };
        foreach (var tile in layout.Partials)
        {
            if (tile.Bounds.Bottom <= top || tile.Bounds.Y >= bottom)
                continue;
            using var bitmap = new SKBitmap(new SKImageInfo(tile.PixelWidth, tile.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
            System.Runtime.InteropServices.Marshal.Copy(tile.Bgra, 0, bitmap.GetPixels(), Math.Min(tile.Bgra.Length, bitmap.ByteCount));
            using var picture = SKImage.FromBitmap(bitmap);
            canvas.DrawImage(picture, new SKRect((float)tile.Bounds.X, (float)tile.Bounds.Y, (float)tile.Bounds.Right, (float)tile.Bounds.Bottom),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), image);
        }

        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var stroke = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Miter };
        var symbolFace = Typeface("Times New Roman", SKFontStyle.Normal);
        var stickingFace = Typeface("Segoe UI", new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));
        foreach (var a in layout.Annotations)
        {
            if (a.Y < top || a.Y >= bottom)
                continue;
            float x = (float)a.X, ay = (float)a.Y, size = (float)a.Size;
            if (a.Kind == AnnotationKind.Accent)
            {
                // As on screen: an open wedge (NotationView.DrawAccent).
                float w = 0.65f * size, h = 0.4f * size;
                stroke.StrokeWidth = 0.16f * size;
                using var path = new SKPath();
                path.MoveTo(x - w, ay - h);
                path.LineTo(x + w, ay);
                path.LineTo(x - w, ay + h);
                canvas.DrawPath(path, stroke);
                continue;
            }
            using var font = new SKFont(a.Kind == AnnotationKind.Sticking ? stickingFace : symbolFace, size);
            // Centred on the point, as the view centres its text box.
            canvas.DrawText(a.Text, x, ay - (font.Metrics.Ascent + font.Metrics.Descent) / 2, SKTextAlign.Center, font, ink);
        }
    }

    private static SKTypeface Typeface(string family, SKFontStyle style) => SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;

    /// <summary>A file name for the song's PDF: its title without the characters Windows does not allow.</summary>
    public static string FileName(Song song) => Path.ChangeExtension(Drumpilot.Notation.Export.SongExport.FileName(song, Drumpilot.Notation.Export.ExportFormat.GuitarPro), ".pdf");
}
