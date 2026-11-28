using AlphaTab.Model;
using AlphaTab.Rendering;
using Drumpilot.Core.Music;
using Drumpilot.Notation;
using SkiaImage = AlphaTab.Platform.Skia.AlphaSkiaBridge.AlphaSkiaImage;

namespace FlatBeams;

/// <summary>
/// Live-feedback test: render the score a second time with coloured noteheads and copy only the notehead rectangles of
/// "judged" notes over the normal page. Same glyphs, same positions, so the whole notehead (x, ghost parentheses, ...) is coloured.
/// </summary>
internal static class ColouredHeads
{
    private static readonly (string Name, byte R, byte G, byte B)[] Judgements =
        [("perfect", 0x2f, 0x9e, 0x44), ("early", 0x1c, 0x7e, 0xd6), ("late", 0xe0, 0x8a, 0x00), ("missed", 0xd6, 0x33, 0x2f)];

    public static void Run(Song song, NotationOptions options, string path)
    {
        var normal = RenderPage(song, options, null, out var heads);
        var page = normal.Rgba;
        var coloured = Judgements.Select(j => RenderPage(song, options, new AlphaTab.Model.Color(j.R, j.G, j.B, 255), out _).Rgba).ToArray();

        // Pretend the player hit bar 1 and 2: cycle through the judgements note by note.
        var i = 0;
        foreach (var (measure, rect) in heads.Where(h => h.Measure < 2))
        {
            var source = coloured[i++ % coloured.Length];
            CopyRect(source, page, normal.Width, rect);
        }
        using var image = AlphaSkia.AlphaSkiaImage.FromPixels(normal.Width, normal.Height, page)!;
        File.WriteAllBytes(path, image.ToPng()!);
    }

    private sealed record Page(int Width, int Height, byte[] Rgba);

    private static Page RenderPage(Song song, NotationOptions options, AlphaTab.Model.Color? headColour, out List<(int Measure, LayoutRect Head)> heads)
    {
        NotationRenderer.Render(song, options); // initialises alphaTab (fonts, engine)
        var settings = (AlphaTab.Settings)typeof(NotationRenderer).GetMethod("CreateSettings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [options])!;
        var converted = ScoreConverter.Convert(song, DrumKitLayout.Weinberg, settings);
        if (headColour is not null)
            foreach (var note in converted.Notes.Keys)
            {
                note.Style = new NoteStyle();
                note.Style.Colors.Set(NoteSubElement.StandardNotationNoteHead, headColour);
                note.Style.Colors.Set(NoteSubElement.StandardNotationEffects, headColour); // ghost parentheses
            }

        var renderer = new ScoreRenderer(settings) { Width = options.Width };
        var parts = new List<(RenderFinishedEventArgs Args, SkiaImage Image)>();
        renderer.PartialRenderFinished.On(p => { if (p.RenderResult is SkiaImage img && p.FirstMasterBarIndex >= 0) parts.Add((p, img)); });
        renderer.RenderScore(converted.Score, new List<double> { 0 }, null!);

        var width = (int)Math.Ceiling(parts.Max(p => p.Args.X + p.Args.Width));
        var height = (int)Math.Ceiling(parts.Max(p => p.Args.Y + p.Args.Height));
        var rgba = new byte[width * height * 4];
        Array.Fill(rgba, (byte)255);
        foreach (var (args, img) in parts)
        {
            var px = img.Image.ReadPixels()!;
            for (var y = 0; y < img.Image.Height; y++)
                for (var x = 0; x < img.Image.Width; x++)
                {
                    int s = (y * img.Image.Width + x) * 4, dx = (int)args.X + x, dy = (int)args.Y + y;
                    if (dx >= width || dy >= height) continue;
                    var d = (dy * width + dx) * 4;
                    var a = px[s + 3];
                    for (var c = 0; c < 3; c++) rgba[d + c] = (byte)(px[s + c] + (255 - a)); // premultiplied over white
                }
        }

        heads = [];
        foreach (var system in renderer.BoundsLookup!.StaffSystems)
            foreach (var masterBar in system.Bars)
                foreach (var bar in masterBar.Bars)
                    foreach (var beat in bar.Beats)
                        foreach (var n in beat.Notes ?? [])
                            heads.Add(((int)masterBar.Index, new LayoutRect(n.NoteHeadBounds.X, n.NoteHeadBounds.Y, n.NoteHeadBounds.W, n.NoteHeadBounds.H)));
        return new Page(width, height, rgba);
    }

    private static void CopyRect(byte[] from, byte[] to, int width, LayoutRect r)
    {
        // A little margin for anti-aliased edges; the rest of the rectangle is identical in both renders.
        int x0 = (int)Math.Floor(r.X) - 2, y0 = (int)Math.Floor(r.Y) - 2, x1 = (int)Math.Ceiling(r.Right) + 2, y1 = (int)Math.Ceiling(r.Bottom) + 2;
        for (var y = Math.Max(0, y0); y < y1; y++)
            Array.Copy(from, (y * width + Math.Max(0, x0)) * 4, to, (y * width + Math.Max(0, x0)) * 4, (x1 - Math.Max(0, x0)) * 4);
    }
}
