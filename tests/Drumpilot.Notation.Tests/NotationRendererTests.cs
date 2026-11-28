using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Tests;

public class NotationRendererTests
{
    private static readonly Song Song = SampleSongs.RockGrooveWithFill();

    [Fact]
    public void The_dark_theme_draws_light_staff_and_symbols()
    {
        // Mean brightness of the opaque pixels (the drawn ink): light for dark paper (#105), black otherwise.
        static double Ink(NotationLayout layout)
        {
            double sum = 0;
            long count = 0;
            foreach (var p in layout.Partials)
                for (var i = 0; i < p.Bgra.Length; i += 4)
                    if (p.Bgra[i + 3] > 200)
                    {
                        sum += (p.Bgra[i] + p.Bgra[i + 1] + p.Bgra[i + 2]) / 3.0;
                        count++;
                    }
            return sum / count;
        }
        Ink(NotationRenderer.Render(Song, new NotationOptions(1200, Dark: true))).ShouldBeGreaterThan(150);
        Ink(NotationRenderer.Render(Song, new NotationOptions(1200))).ShouldBeLessThan(100); // black symbols, grey staff lines, blue bar numbers
    }

    [Fact]
    public void Renders_images_and_maps_every_note_to_a_notehead()
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200));

        layout.Partials.ShouldNotBeEmpty();
        layout.Partials.ShouldAllBe(p => p.Bgra.Length == p.PixelWidth * p.PixelHeight * 4);
        layout.Notes.Count.ShouldBe(Song.Measures.Sum(m => m.Notes.Count));
        layout.Notes.ShouldAllBe(n => n.Head.Width > 0 && n.Head.Height > 0 && n.Head.Right <= layout.Width + 1 && n.Head.Bottom <= layout.Height + 1);
        layout.Measures.Select(m => m.MeasureIndex).ShouldBe([0, 1, 2, 3]);
    }

    [Fact]
    public void Beats_are_sorted_and_carry_their_offset()
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200));
        var first = layout.Beats.Where(b => b.MeasureIndex == 0).ToList();

        // One voice (#94): 8 eighths, the kicks are part of the chords → offsets 0..3360.
        first.Select(b => b.Offset).Distinct().ShouldBe([0L, 480, 960, 1440, 1920, 2400, 2880, 3360]);
        first.Count(b => b.Offset == 0).ShouldBe(1); // hi-hat and kick on 1 are one beat
    }

    [Fact]
    public void Feet_are_drawn_below_hands()
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200));
        var bar1 = layout.Notes.Where(n => n.Note.MeasureIndex == 0).ToList();
        var kick = bar1.Where(n => n.Note.Note.Instrument == DrumInstrument.Kick).Average(n => n.Head.CenterY);
        var snare = bar1.Where(n => n.Note.Note.Instrument == DrumInstrument.Snare).Average(n => n.Head.CenterY);
        var hiHat = bar1.Where(n => n.Note.Note.Instrument == DrumInstrument.HiHat).Average(n => n.Head.CenterY);
        hiHat.ShouldBeLessThan(snare);
        snare.ShouldBeLessThan(kick);
    }

    [Fact]
    public void Measures_know_where_their_staff_lines_are()
    {
        // Wrong hits are drawn on their instrument's staff step (#29).
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200));
        var kit = DrumKitLayout.Weinberg;
        foreach (var n in layout.Notes)
        {
            var measure = layout.Measures.Single(m => m.MeasureIndex == n.Note.MeasureIndex);
            measure.HalfSpace.ShouldBeGreaterThan(3);
            measure.StaffY(kit.Glyphs[kit.ArticulationIndex(n.Note.Note)].StaffLine).ShouldBe(n.Head.CenterY, 1.5);
        }
    }

    [Fact]
    public void A_head_colour_changes_only_the_noteheads()
    {
        // The live-feedback layers (#29): same layout, the heads in colour.
        var normal = NotationRenderer.Render(Song, new NotationOptions(1200));
        var green = NotationRenderer.Render(Song, new NotationOptions(1200, HeadColor: new RgbColor(0x22, 0xA3, 0x5A)));
        green.Notes.Select(n => n.Head).ShouldBe(normal.Notes.Select(n => n.Head));
        // Pixels are BGRA (Skia's native order on Windows): green above blue and red.
        static int Greenish(NotationLayout layout) =>
            layout.Partials.Sum(p => Enumerable.Range(0, p.Bgra.Length / 4).Count(i => p.Bgra[i * 4 + 3] > 200 && p.Bgra[i * 4 + 1] > p.Bgra[i * 4] + 40 && p.Bgra[i * 4 + 1] > p.Bgra[i * 4 + 2] + 100));
        Greenish(normal).ShouldBe(0);
        Greenish(green).ShouldBeGreaterThan(500);
        var orange = NotationRenderer.Render(Song, new NotationOptions(1200, HeadColor: new RgbColor(0xF5, 0x9E, 0x0B)));
        orange.Partials.Sum(p => Enumerable.Range(0, p.Bgra.Length / 4).Count(i => p.Bgra[i * 4 + 3] == 255 && p.Bgra[i * 4 + 2] > 0xE0 && p.Bgra[i * 4] < 0x30))
            .ShouldBeGreaterThan(500); // red in byte 2, blue in byte 0
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 2)]
    [InlineData(4, 1)]
    public void Bars_per_row_controls_the_number_of_systems(int barsPerRow, int systems)
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200, BarsPerRow: barsPerRow));
        layout.Measures.Select(m => Math.Round(m.Bounds.Y)).Distinct().Count().ShouldBe(systems);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void A_fixed_number_of_bars_per_row_fills_the_last_row_too(int barsPerRow)
    {
        // #150: a one-bar excerpt (the summary's worst bars) fills its card; with 3 per row the 4th bar is a row of its own.
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200, BarsPerRow: barsPerRow));
        var rows = layout.Measures.GroupBy(m => Math.Round(m.Bounds.Y)).Select(r => r.Max(m => m.Bounds.Right)).ToList();
        rows.ShouldAllBe(right => Math.Abs(right - rows[0]) < 2);
        layout.Measures[^1].Bounds.Width.ShouldBeGreaterThan(600);
    }

    [Fact]
    public void Zoom_scales_the_page()
    {
        var normal = NotationRenderer.Render(Song, new NotationOptions(1200, Scale: 1.0, BarsPerRow: 2));
        var zoomed = NotationRenderer.Render(Song, new NotationOptions(1200, Scale: 1.5, BarsPerRow: 2));
        zoomed.Height.ShouldBeGreaterThan(normal.Height * 1.3);
    }

    [Fact]
    public void Horizontal_mode_puts_everything_on_one_line()
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1200, Mode: NotationLayoutMode.Horizontal));
        layout.Measures.Select(m => Math.Round(m.Bounds.Y)).Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public void Writes_a_preview_image_for_visual_review()
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1300, Scale: 1.2, BarsPerRow: 2));
        var path = Path.Combine(AppContext.BaseDirectory, "notation-preview.png");
        PreviewImage.Write(layout, path);
        File.Exists(path).ShouldBeTrue();
    }
}

/// <summary>Composes the partials into one PNG (test/diagnostic helper).</summary>
internal static class PreviewImage
{
    public static void Write(NotationLayout layout, string path)
    {
        var width = (int)Math.Ceiling(layout.Partials.Max(p => p.Bounds.X + p.PixelWidth));
        var height = (int)Math.Ceiling(layout.Partials.Max(p => p.Bounds.Y + p.PixelHeight));
        var page = new byte[width * height * 4];
        Array.Fill(page, (byte)255);
        foreach (var p in layout.Partials)
        {
            var x0 = (int)Math.Round(p.Bounds.X);
            var y0 = (int)Math.Round(p.Bounds.Y);
            for (var y = 0; y < p.PixelHeight && y0 + y < height; y++)
                for (var x = 0; x < p.PixelWidth && x0 + x < width; x++)
                {
                    var src = (y * p.PixelWidth + x) * 4;
                    var dst = ((y0 + y) * width + x0 + x) * 4;
                    var a = p.Bgra[src + 3] / 255.0;
                    for (var c = 0; c < 3; c++)
                        page[dst + c] = (byte)(p.Bgra[src + c] + page[dst + c] * (1 - a)); // premultiplied over white
                }
        }
        using var image = AlphaSkia.AlphaSkiaImage.FromPixels(width, height, page);
        File.WriteAllBytes(path, image!.ToPng()!);
    }
}
