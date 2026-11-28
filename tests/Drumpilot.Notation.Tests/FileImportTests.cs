using Drumpilot.Core.Music;
using Drumpilot.Notation.Import;

namespace Drumpilot.Notation.Tests;

/// <summary>#32: reading files into the import pipeline.</summary>
public class FileImportTests
{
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

    // A Guitar Pro 7 file made from a Core song: the converter (#8) and alphaTab's exporter.
    private static byte[] Gp7(Song song)
    {
        lock (NotationRenderer.AlphaTabSync)
        {
            var settings = NotationRenderer.CreateSettings(new NotationOptions(1000));
            var score = ScoreConverter.Convert(song, DrumKitLayout.Weinberg, settings).Score;
            return new AlphaTab.Exporter.Gp7Exporter().Export(score, settings).Buffer.Raw.ToArray();
        }
    }

    [Fact]
    public void A_guitar_pro_file_gives_metadata_tracks_sections_and_a_hash()
    {
        var song = SampleSongs.RockGrooveWithFill() with { Metadata = new SongMetadata("Groove Test", "Test Band") };
        var data = Gp7(song);
        var file = FileImport.Read(data, @"C:\music\groove.gp");

        (file.FileName, file.Format, file.FormatKey).ShouldBe(("groove.gp", "Guitar Pro 7", "gp"));
        (file.Title, file.Artist, file.Bars).ShouldBe(("Groove Test", "Test Band", 4));
        file.TempoBpm.ShouldBe(song.InitialTempoBpm);
        file.Duration.TotalSeconds.ShouldBe(4 * 4 * 60 / song.InitialTempoBpm, 0.01); // written bars, repeats not unfolded
        file.Tracks.Count.ShouldBe(1);
        file.Tracks[0].IsPercussion.ShouldBeTrue();
        file.DrumTrack.ShouldBe(0);
        file.Sections.ShouldBe([new ImportedSection("Groove", 1, 2), new ImportedSection("Fill", 3, 4)]);
        file.Hash.Length.ShouldBe(64);
        file.Hash.ShouldBe(FileImport.Hash(data));
        file.Data.ShouldBeSameAs(data);
    }

    [Fact]
    public void Musicxml_with_a_piano_and_a_drum_part_proposes_the_drums()
    {
        var path = Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml");
        var file = FileImport.Read(File.ReadAllBytes(path), path);
        file.Format.ShouldBe("MusicXML");
        file.Title.ShouldBe("Import Test");
        file.Tracks.Select(t => (t.Name, t.IsPercussion)).ShouldBe([("Piano", false), ("Drums", true)]);
        file.DrumTrack.ShouldBe(1);
        file.Bars.ShouldBe(2);
        file.TempoBpm.ShouldBe(100);
    }

    [Fact]
    public void Compressed_musicxml_reads_like_the_plain_file()
    {
        // #34: .mxl is a zip with META-INF/container.xml pointing at the score.
        var xml = File.ReadAllBytes(Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml"));
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("META-INF/container.xml").Open()))
                writer.Write("""<?xml version="1.0" encoding="UTF-8"?><container><rootfiles><rootfile full-path="score.musicxml"/></rootfiles></container>""");
            using var score = zip.CreateEntry("score.musicxml").Open();
            score.Write(xml);
        }
        var file = FileImport.Read(buffer.ToArray(), "song.mxl");
        file.Format.ShouldBe("MusicXML (compressed)");
        file.FormatKey.ShouldBe("mxl");
        file.Tracks.Select(t => t.Name).ShouldBe(["Piano", "Drums"]);
        file.ToSong(file.DrumTrack!.Value).Song.Measures[0].Notes.Count.ShouldBe(4);
    }

    [Fact]
    public void Unsupported_or_damaged_files_give_a_readable_error()
    {
        Should.Throw<ImportException>(() => FileImport.Read([1, 2, 3], "song.mp3")).Message.ShouldContain("cannot be imported");
        Should.Throw<ImportException>(() => FileImport.Read([1, 2, 3, 4, 5, 6, 7, 8], "broken.gp5")).Message.ShouldContain("could not be read");
        FileImport.CanRead("x.GP5").ShouldBeTrue();
        FileImport.CanRead("x.mid").ShouldBeTrue(); // #35
        FileImport.CanRead("x.pdf").ShouldBeTrue(); // #73
        FileImport.CanWatch("x.PDF").ShouldBeFalse(); // most PDFs in a folder are not drum sheets
        FileImport.CanWatch("x.gp5").ShouldBeTrue();
        FileImport.CanRead("x.mp3").ShouldBeFalse();
    }

    [Fact]
    public void The_owners_files_all_load()
    {
        // testdata/private holds the owner's own files (never committed); this runs only where they are.
        var dir = Path.Combine(Root, "testdata", "private");
        var files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir).Where(FileImport.CanRead).ToList() : [];
        Assert.SkipWhen(files.Count == 0, "No private test files.");
        var read = files.Select(f => FileImport.Read(File.ReadAllBytes(f), f)).ToList();
        read.ShouldAllBe(f => f.Bars > 0 && f.Tracks.Count > 0);
        read.Count(f => f.DrumTrack is not null).ShouldBeGreaterThan(files.Count / 2);
    }

    [Fact]
    public void Unnamed_sections_get_a_number()
    {
        FileImport.SectionName(new AlphaTab.Model.Section { Text = "Verse", Marker = "A" }, 0).ShouldBe("Verse");
        FileImport.SectionName(new AlphaTab.Model.Section { Text = " ", Marker = "B" }, 1).ShouldBe("B");
        FileImport.SectionName(new AlphaTab.Model.Section { Text = "", Marker = "" }, 2).ShouldBe("Section 3");
    }
}
