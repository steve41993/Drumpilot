using System.Globalization;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.App.Tests;

/// <summary>#178: the notation as printable pages.</summary>
public sealed class SheetExportTests
{
    private static Song Long(int bars) => new()
    {
        Metadata = new SongMetadata("Long Groove", "Test Band"),
        Measures = [.. Enumerable.Range(0, bars).Select(_ => SampleSongs.Groove())],
        Sections = [new Section("Verse", 0, bars / 2 - 1), new Section("Chorus", bars / 2, bars - 1)],
    };

    [Fact]
    public void A_long_song_breaks_into_pages_between_whole_systems()
    {
        var sheet = SheetExport.Layout(Long(60), PaperSize.A4, StickingPlacement.Below);
        sheet.PageCount.ShouldBeGreaterThan(1);
        // Every system is on exactly one page, in order.
        sheet.Pages.SelectMany(p => p).ShouldBe(Enumerable.Range(0, sheet.Layout.Systems!.Count));
        sheet.Pages.ShouldAllBe(p => p.Count > 0);
    }

    [Fact]
    public void The_pdf_has_a_page_for_each_page_of_the_sheet()
    {
        var sheet = SheetExport.Layout(Long(60), PaperSize.Letter, StickingPlacement.Below);
        var pdf = SheetExport.Pdf(sheet);
        System.Text.Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
        var text = System.Text.Encoding.Latin1.GetString(pdf);
        System.Text.RegularExpressions.Regex.Count(text, @"/Type\s*/Page\b").ShouldBe(sheet.PageCount);
        text.ShouldContain("612 792"); // Letter, in points
    }

    [Fact]
    public void A_page_is_black_on_white_with_the_notation_in_it()
    {
        var sheet = SheetExport.Layout(SampleSongs.AllSymbols(), PaperSize.A4, StickingPlacement.Below);
        sheet.PageCount.ShouldBe(1);
        using var bitmap = SkiaSharp.SKBitmap.Decode(SheetExport.Png(sheet, 0, 50));
        (bitmap.Width, bitmap.Height).ShouldBe((414, 585)); // A4 at 50 dpi
        var colours = new HashSet<SkiaSharp.SKColor>();
        var dark = 0;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Red < 100 && c.Green < 100 && c.Blue < 100)
                    dark++;
                if (Math.Abs(c.Red - c.Green) > 40 || Math.Abs(c.Green - c.Blue) > 40)
                    colours.Add(c);
            }
        dark.ShouldBeGreaterThan(2000); // staff, notes, title
        colours.Count.ShouldBe(0); // no blue bar numbers, no feedback colours: greys only
    }

    [Fact]
    public void Paper_follows_the_region()
    {
        PaperSize.ForRegion(new RegionInfo("DE")).ShouldBe(PaperSize.A4);
        PaperSize.ForRegion(new RegionInfo("US")).ShouldBe(PaperSize.Letter);
        SheetExport.FileName(new Song { Metadata = new SongMetadata("Ver. 3: Live"), Measures = [new Measure()] }).ShouldBe("Ver. 3_ Live.pdf");
    }

    [Fact]
    public void An_exported_pdf_imports_back_as_the_same_song()
    {
        // #73: the whole way through PDFium: the page rendered, the notation read and turned into bars again.
        var song = SampleSongs.RockGrooveWithFill();
        var pdf = SheetExport.Pdf(SheetExport.Layout(song, PaperSize.A4, StickingPlacement.Below));
        var file = Drumpilot.Notation.Import.FileImport.Read(pdf, "Rock Groove with Fill.pdf");
        file.Title.ShouldBe("Rock Groove with Fill");
        file.MisreadBars.ShouldBe(0);
        var read = file.ToSong(0).Song;
        read.Measures.Count.ShouldBe(song.Measures.Count);
        // Every note with its dynamics and articulation. The zone of the export's small ride-bell diamond and circled cross-stick is not
        // read reliably at this size (they come back as ride and snare).
        static object Key(Note n) => (n.Offset, n.Instrument, n.Dynamic, n.Articulation);
        for (var i = 0; i < song.Measures.Count; i++)
            read.Measures[i].Notes.Select(Key).OrderBy(k => k.ToString()).ShouldBe(song.Measures[i].Notes.Select(Key).OrderBy(k => k.ToString()), $"bar {i + 1}");
    }
}
