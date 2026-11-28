using System.Globalization;
using System.Text;
using Drumpilot.Core.Music;
using Drumpilot.Notation.Import;
using Drumpilot.Notation.Import.Sheet;

namespace Drumpilot.Notation.Tests;

/// <summary>#73: drum notation read back from a picture of the sheet.</summary>
public class SheetReaderTests
{
    private const long Q = Ticks.PerQuarter, E = Q / 2, S = Q / 4, T = Q / 3;

    private static string Root
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Drumpilot.slnx")))
                dir = dir.Parent;
            return dir!.FullName;
        }
    }

    // Drumpilot's own notation drawn at about 14 pixels per staff space (the size PDF pages are read at), and read back.
    private static List<Measure> RoundTrip(Song song)
    {
        var systems = SheetReader.Read(SheetImages.Draw(song, scale: 1.5), 0);
        var (measures, mismatched) = SheetSong.Measures(systems);
        mismatched.ShouldBe(0);
        return measures;
    }

    private static void ShouldMatch(List<Measure> read, Song song)
    {
        read.Count.ShouldBe(song.Measures.Count);
        for (var i = 0; i < read.Count; i++)
        {
            var want = song.Measures[i];
            read[i].TimeSignature.ShouldBe(want.TimeSignature, $"bar {i + 1}");
            read[i].Notes.Select(Key).Order().ShouldBe(want.Notes.Select(Key).Order(), $"bar {i + 1}");
        }
    }

    private static string Key(Note n) => $"{n.Offset}:{n.Instrument}:{n.Zone}:{n.Dynamic}:{n.Articulation}";

    [Fact]
    public void A_groove_with_a_fill_reads_back_note_for_note()
    {
        // 8th hi-hats, 16th fill around the toms, crash, triplets, ride bell, cross-stick, open hi-hat and hi-hat foot; repeats.
        var song = SampleSongs.RockGrooveWithFill();
        var read = RoundTrip(song);
        ShouldMatch(read, song);
        read[0].RepeatStart.ShouldBeTrue();
        read[1].RepeatCount.ShouldBe(2);
    }

    [Fact]
    public void Sixteenths_rests_dots_ghost_notes_and_a_change_of_time_read_back()
    {
        var song = new Song
        {
            Metadata = new SongMetadata("Grooves"),
            Measures =
            [
                new Measure { Notes = [.. Enumerable.Range(0, 16).Select(i => new Note(i * S, DrumInstrument.HiHat)),
                    new Note(Q, DrumInstrument.Snare), new Note(3 * Q, DrumInstrument.Snare),
                    new Note(0, DrumInstrument.Kick), new Note(S, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Kick), new Note(2 * Q + E, DrumInstrument.Kick)] },
                new Measure { Notes = [.. Enumerable.Range(0, 7).Select(i => new Note(i * E, DrumInstrument.HiHat)), new Note(7 * E, DrumInstrument.HiHat, Articulation: Articulation.Open),
                    new Note(Q, DrumInstrument.Snare), new Note(Q + 3 * S, DrumInstrument.Snare, Dynamic: Dynamic.Ghost), new Note(3 * Q, DrumInstrument.Snare),
                    new Note(0, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Kick)] },
                // Quarter, 8th and 16th rests.
                new Measure { Notes = [new Note(Q, DrumInstrument.Crash1), new Note(Q, DrumInstrument.Kick), new Note(2 * Q + E, DrumInstrument.Snare),
                    new Note(3 * Q + S, DrumInstrument.Tom1), new Note(3 * Q + 2 * S, DrumInstrument.Tom2), new Note(3 * Q + 3 * S, DrumInstrument.FloorTom)] },
                // Dotted 8th + 16th, the ride on the top line.
                new Measure { Notes = [.. Enumerable.Range(0, 4).Select(i => new Note(i * Q, DrumInstrument.Ride)),
                    new Note(0, DrumInstrument.Kick), new Note(3 * S, DrumInstrument.Kick), new Note(Q, DrumInstrument.Snare),
                    new Note(2 * Q, DrumInstrument.Kick), new Note(2 * Q + 3 * S, DrumInstrument.Kick), new Note(3 * Q, DrumInstrument.Snare)] },
                new Measure { TimeSignature = new TimeSignature(3, 4), Notes = [.. Enumerable.Range(0, 9).Select(i => new Note(i * T, DrumInstrument.Snare)), new Note(0, DrumInstrument.Kick)] },
                new Measure { Notes = [new Note(0, DrumInstrument.Crash1), new Note(0, DrumInstrument.Kick)] },
            ],
        };
        ShouldMatch(RoundTrip(song), song);
    }

    [Fact]
    public void A_bar_takes_its_time_signature_from_its_length()
    {
        SheetSong.Infer(4 * Q).ShouldBe(TimeSignature.FourFour);
        SheetSong.Infer(3 * Q).ShouldBe(new TimeSignature(3, 4));
        SheetSong.Infer(7 * E).ShouldBe(new TimeSignature(7, 8));
        SheetSong.Infer(0).ShouldBeNull();
    }

    [Fact]
    public void Noteheads_follow_the_common_drum_key()
    {
        static DrumSound? Sound(int line, HeadKind kind, bool open = false) => SheetSong.Sound(new SheetHead(line, kind, false, 0, 0), open);
        Sound(7, HeadKind.Filled).ShouldBe(new DrumSound(DrumInstrument.Kick));
        Sound(3, HeadKind.Filled).ShouldBe(new DrumSound(DrumInstrument.Snare));
        Sound(5, HeadKind.Filled).ShouldBe(new DrumSound(DrumInstrument.FloorTom));
        Sound(-1, HeadKind.Cross).ShouldBe(new DrumSound(DrumInstrument.HiHat));
        Sound(-1, HeadKind.Cross, open: true).ShouldBe(new DrumSound(DrumInstrument.HiHat, Articulation: Articulation.Open));
        Sound(-2, HeadKind.Cross).ShouldBe(new DrumSound(DrumInstrument.Crash1));
        Sound(0, HeadKind.Cross).ShouldBe(new DrumSound(DrumInstrument.Ride));
        Sound(0, HeadKind.Diamond).ShouldBe(new DrumSound(DrumInstrument.Ride, Zone.Bell));
        Sound(3, HeadKind.CircleCross).ShouldBe(new DrumSound(DrumInstrument.Snare, Zone.CrossStick));
        Sound(9, HeadKind.Cross).ShouldBe(new DrumSound(DrumInstrument.HiHatPedal));
    }

    [Fact]
    public void The_owners_lesson_sheet_reads_completely()
    {
        // A downloaded sheet (never committed): four one-bar fills drawn as pictures, with 8th-note triplets, an accent, ghost notes
        // and an 8th rest. Runs only where the file is.
        var path = Path.Combine(Root, "testdata", "private", "getting-more-creative-8th-note-triplets.pdf");
        Assert.SkipUnless(File.Exists(path), "The owner's lesson sheet is not here.");
        var file = FileImport.Read(File.ReadAllBytes(path), path);
        file.Format.ShouldBe("PDF");
        file.Title.ShouldBe("Getting More Creative - 8th Note Triplets");
        file.Sections.Select(s => (s.Name, s.FirstBar, s.LastBar)).ShouldBe([("Fill 1", 1, 1), ("Fill 2", 2, 2), ("Fill 3", 3, 3), ("Fill 4", 4, 4)]);
        file.MisreadBars.ShouldBe(0);
        file.CanQuantize.ShouldBeFalse();
        var song = file.ToSong(0).Song;
        song.Measures.ShouldAllBe(m => m.TimeSignature == TimeSignature.FourFour);
        song.Measures.Select(m => m.Notes.Count).ShouldBe([12, 12, 12, 11]);
        // Every note on an 8th-note triplet.
        song.Measures.SelectMany(m => m.Notes).ShouldAllBe(n => n.Offset % T == 0);
        song.Measures[1].Notes.Count(n => n.Dynamic == Dynamic.Ghost).ShouldBe(8);
        song.Measures[1].Notes[0].ShouldBe(new Note(0, DrumInstrument.Snare, Dynamic: Dynamic.Accent));
        // Fill 4 ends in an 8th rest.
        song.Measures[3].Notes.Max(n => n.Offset).ShouldBe(3 * Q + T);
    }

    [Fact]
    public void A_file_that_is_not_a_pdf_says_so()
    {
        var e = Should.Throw<ImportException>(() => FileImport.Read(Encoding.ASCII.GetBytes("not a pdf at all"), "sheet.pdf"));
        e.Message.ShouldContain("sheet.pdf could not be read");
    }

    [Fact]
    public void A_pdf_without_notation_says_so()
    {
        var e = Should.Throw<ImportException>(() => FileImport.Read(TextPdf("Invoice 2026"), "letter.pdf"));
        e.Message.ShouldContain("contains no drum notation");
    }

    // A one-page PDF with a line of text and nothing else.
    private static byte[] TextPdf(string text)
    {
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {31 + text.Length} >>\nstream\nBT /F1 24 Tf 72 720 Td ({text}) Tj ET\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets)
            pdf.Append(CultureInfo.InvariantCulture, $"{o:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
