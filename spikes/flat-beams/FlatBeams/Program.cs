// Spike: horizontal beams and number-only triplets in alphaTab via a publicized subclass (no fork).
using AlphaTab.Rendering;
using Drumpilot.Core.Music;
using Drumpilot.Notation;
using FlatBeams;

var outDir = args.Length > 0 ? args[0] : AppContext.BaseDirectory;
var song = Fills.Song();

Save(NotationRenderer.Render(song, new NotationOptions(1300, BarsPerRow: 1)), Path.Combine(outDir, "before.png"));
FlatBeamRendering.Install();
Save(NotationRenderer.Render(song, new NotationOptions(1300, BarsPerRow: 1)), Path.Combine(outDir, "after.png"));
ColouredHeads.Run(SampleSongs.AllSymbols(), new NotationOptions(1300, BarsPerRow: 2), Path.Combine(outDir, "coloured-heads.png"));
ColouredHeads.Run(song, new NotationOptions(1300, BarsPerRow: 1), Path.Combine(outDir, "coloured-heads-fills.png"));
Console.WriteLine($"written to {outDir}");

static void Save(NotationLayout layout, string path)
{
    using var canvas = new AlphaSkia.AlphaSkiaCanvas();
    canvas.BeginRender((int)Math.Ceiling(layout.Width), (int)Math.Ceiling(layout.Height), 1);
    canvas.Color = AlphaSkia.AlphaSkiaCanvas.RgbaToColor(255, 255, 255, 255);
    canvas.FillRect(0, 0, (float)layout.Width, (float)layout.Height);
    foreach (var p in layout.Partials)
    {
        using var img = AlphaSkia.AlphaSkiaImage.FromPixels(p.PixelWidth, p.PixelHeight, p.Rgba)!;
        canvas.DrawImage(img, (float)p.Bounds.X, (float)p.Bounds.Y, (float)p.Bounds.Width, (float)p.Bounds.Height);
    }
    using var result = canvas.EndRender()!;
    File.WriteAllBytes(path, result.ToPng()!);
}

namespace FlatBeams
{
    /// <summary>The four fills from the user's example (#93 discussion): triplet 8ths, one bar each.</summary>
    internal static class Fills
    {
        private const long T = Ticks.PerQuarter / 3;

        public static Song Song()
        {
            DrumInstrument F = DrumInstrument.FloorTom, S = DrumInstrument.Snare, H = DrumInstrument.Tom1, M = DrumInstrument.Tom2;
            var fills = new[]
            {
                new[] { F, S, S, H, S, S, F, S, S, H, S, S },
                new[] { S, S, S, H, S, S, F, S, S, F, S, S },
                new[] { F, S, S, F, H, H, F, M, H, F, M, S },
                new[] { H, H, H, H, H, F, F, S, F, S, F },
            };
            var measures = fills.Select((fill, i) => new Measure
            {
                Notes = fill.Select((instrument, k) => new Note(k * T, instrument,
                    Dynamic: i == 1 ? (k == 0 ? Dynamic.Accent : k % 3 == 0 ? Dynamic.Normal : Dynamic.Ghost) : Dynamic.Normal)).ToList(),
            }).ToList();
            return new Song
            {
                Metadata = new SongMetadata("Fills"),
                InitialTempoBpm = 90,
                Measures = measures,
                Sections = [.. Enumerable.Range(0, 4).Select(i => new Section($"Fill {i + 1}", i, i))],
            };
        }
    }
}
