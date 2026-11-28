using SkiaSharp;

// Draws Drumpilot's logo (#170, "Note on the beat": a note head on its stem sitting on a beat line, white on the accent tile) into
// the Windows icon (16–256 px, PNG entries) and a 512 px PNG. The same shapes as src/Drumpilot.App/Controls/LogoMark.axaml and
// docs/mockups/logo/logo-options.svg (mark B), in a 96 × 96 design grid.
//
//   dotnet run --project tools/IconMaker -- src/Drumpilot.App/Assets

var output = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
Directory.CreateDirectory(output);
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var pngs = sizes.Select(size => (size, Png(size))).ToList();
WriteIco(Path.Combine(output, "drumpilot.ico"), pngs);
File.WriteAllBytes(Path.Combine(output, "drumpilot-512.png"), Png(512));
Console.WriteLine($"Wrote drumpilot.ico ({string.Join(", ", sizes)} px) and drumpilot-512.png to {output}");
return 0;

static byte[] Png(int size)
{
    using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
    var canvas = surface.Canvas;
    canvas.Clear(SKColors.Transparent);
    var s = size / 96f;
    // Small icons get lines of at least about a pixel, so the stem and the beat line stay visible.
    float Line(float units) => Math.Max(units * s, size <= 32 ? 1.25f : 0);
    using var tile = new SKPaint { Color = new SKColor(0x5B, 0x9C, 0xF6), IsAntialias = true };
    canvas.DrawRoundRect(new SKRect(0, 0, size, size), 22 * s, 22 * s, tile);
    using var white = new SKPaint { Color = SKColors.White, IsAntialias = true, StrokeCap = SKStrokeCap.Round, Style = SKPaintStyle.Stroke };
    // The beat line, a little transparent.
    white.StrokeWidth = Line(4);
    white.Color = new SKColor(255, 255, 255, 140);
    canvas.DrawLine(16 * s, 62 * s, 80 * s, 62 * s, white);
    // The stem.
    white.Color = SKColors.White;
    canvas.DrawLine(48 * s, 20 * s, 48 * s, 80 * s, white);
    // The flag.
    white.StrokeWidth = Line(7);
    canvas.DrawLine(50 * s, 21 * s, 68 * s, 30 * s, white);
    // The note head, tilted.
    using var head = new SKPaint { Color = SKColors.White, IsAntialias = true };
    canvas.Save();
    canvas.RotateDegrees(-22, 38 * s, 62 * s);
    canvas.DrawOval(38 * s, 62 * s, 13 * s, 9.5f * s, head);
    canvas.Restore();
    using var image = surface.Snapshot();
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

// An .ico with PNG entries (Windows Vista and later read them at every size).
static void WriteIco(string path, List<(int Size, byte[] Png)> images)
{
    using var file = File.Create(path);
    using var writer = new BinaryWriter(file);
    writer.Write((ushort)0); // reserved
    writer.Write((ushort)1); // icon
    writer.Write((ushort)images.Count);
    var offset = 6 + 16 * images.Count;
    foreach (var (size, png) in images)
    {
        writer.Write((byte)(size >= 256 ? 0 : size)); // 0 = 256
        writer.Write((byte)(size >= 256 ? 0 : size));
        writer.Write((byte)0); // no palette
        writer.Write((byte)0);
        writer.Write((ushort)1); // planes
        writer.Write((ushort)32); // bits per pixel
        writer.Write(png.Length);
        writer.Write(offset);
        offset += png.Length;
    }
    foreach (var (_, png) in images)
        writer.Write(png);
}
