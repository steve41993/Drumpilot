using Drumpilot.Core.Music;
using Drumpilot.Notation.Import;

namespace Drumpilot.Notation.Tests;

/// <summary>#36: drum tracks of imported files onto the Core model.</summary>
public class DrumTrackConverterTests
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

    private static ImportedFile Gp7(Song song)
    {
        byte[] data;
        lock (NotationRenderer.AlphaTabSync)
        {
            var settings = NotationRenderer.CreateSettings(new NotationOptions(1000));
            var score = ScoreConverter.Convert(song, DrumKitLayout.Weinberg, settings).Score;
            data = new AlphaTab.Exporter.Gp7Exporter().Export(score, settings).Buffer.Raw.ToArray();
        }
        return FileImport.Read(data, "round-trip.gp");
    }

    // Accents are drawn by Drumpilot, not exported to alphaTab (#93); everything else must come back.
    private static IEnumerable<(int Measure, long Offset, DrumInstrument, Zone, Dynamic, Articulation)> Content(Song song) =>
        song.Measures.SelectMany((m, i) => m.Notes.Select(n => (i, n.Offset, n.Instrument, n.Zone,
            n.Dynamic == Dynamic.Accent ? Dynamic.Normal : n.Dynamic, n.Articulation & ~Articulation.Closed)))
            .OrderBy(n => n.i).ThenBy(n => n.Offset).ThenBy(n => n.Instrument);

    [Fact]
    public void Our_own_export_comes_back_with_every_symbol()
    {
        var song = SampleSongs.AllSymbols();
        var result = Gp7(song).ToSong(0);
        result.Unmapped.ShouldBeEmpty();
        Content(result.Song).ShouldBe(Content(song));
        result.Song.Measures.Select(m => m.TimeSignature).ShouldBe(song.Measures.Select(m => m.TimeSignature));
        result.Song.Sections.ShouldBe(song.Sections);
        result.Song.Validate().ShouldBeEmpty();
    }

    [Fact]
    public void Repeats_tempo_and_sections_stay_as_written()
    {
        var song = SampleSongs.RockGrooveWithFill();
        var result = Gp7(song).ToSong(0).Song;
        result.Measures.Select(m => (m.RepeatStart, m.RepeatCount)).ShouldBe(song.Measures.Select(m => (m.RepeatStart, m.RepeatCount)));
        result.InitialTempoBpm.ShouldBe(song.InitialTempoBpm);
        result.Sections.ShouldBe(song.Sections);
        Content(result).ShouldBe(Content(song));
    }

    [Fact]
    public void General_midi_sounds_map_and_unknown_ones_wait_for_the_player()
    {
        var path = Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml");
        var file = FileImport.Read(File.ReadAllBytes(path), path);
        var result = file.ToSong(file.DrumTrack!.Value);
        result.Song.Measures[0].Notes.Select(n => (n.Offset, n.Instrument)).ShouldBe(
            [(0L, DrumInstrument.Kick), (960L, DrumInstrument.Snare), (1920L, DrumInstrument.Kick), (2880L, DrumInstrument.Snare)]);
        result.Unmapped.ShouldBe([new UnmappedSound(63, "Open Hi Conga", 1)]); // left out until assigned
        result.Song.Measures[1].Notes.Count.ShouldBe(3);

        var assigned = file.ToSong(1, new Dictionary<int, DrumSound?> { [63] = new DrumSound(DrumInstrument.Tom1) });
        assigned.Unmapped.ShouldBeEmpty();
        assigned.Song.Measures[1].Notes[^1].ShouldBe(new Note(2880, DrumInstrument.Tom1));

        var ignored = file.ToSong(1, new Dictionary<int, DrumSound?> { [63] = null });
        (ignored.Unmapped.Count, ignored.IgnoredNotes).ShouldBe((0, 1));
    }

    [Fact]
    public void Sounds_without_a_voice_have_defaults_the_review_can_change()
    {
        // Owner, 2026-11-01: cabasa → open hi-hat (main drum track only), bongos → toms, sticks → cross-stick;
        // vibraslap, metronome and notes without a sound are ignored.
        GeneralMidiDrums.Substitute(69, mainTrack: true).ShouldBe((true, new DrumSound(DrumInstrument.HiHat, Articulation: Articulation.Open)));
        GeneralMidiDrums.Substitute(69, mainTrack: false).ShouldBe((true, (DrumSound?)null));
        GeneralMidiDrums.Substitute(60, true).Sound!.Instrument.ShouldBe(DrumInstrument.Tom1);
        GeneralMidiDrums.Substitute(61, true).Sound!.Instrument.ShouldBe(DrumInstrument.FloorTom);
        GeneralMidiDrums.Substitute(31, true).Sound.ShouldBe(new DrumSound(DrumInstrument.Snare, Zone.CrossStick));
        GeneralMidiDrums.Substitute(58, true).ShouldBe((true, (DrumSound?)null));
        GeneralMidiDrums.Substitute(-1, true).ShouldBe((true, (DrumSound?)null));
        GeneralMidiDrums.Substitute(63, true).Known.ShouldBeFalse(); // conga: the player decides
    }

    [Fact]
    public void Musicxml_drums_without_midi_numbers_are_read_from_their_staff_line()
    {
        // #34: notation programs may write unpitched notes without instruments; the staff line tells the drum.
        var xml = File.ReadAllText(Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml"));
        xml = System.Text.RegularExpressions.Regex.Replace(xml, @"<midi-instrument id=""P2[^
]*</midi-instrument>", "");
        xml = System.Text.RegularExpressions.Regex.Replace(xml, @"<instrument id=""P2-Id+""/>", "");
        var file = FileImport.Read(System.Text.Encoding.UTF8.GetBytes(xml), "plain.musicxml");
        var result = file.ToSong(1);
        result.Song.Measures[0].Notes.Select(n => n.Instrument).ShouldBe(
            [DrumInstrument.Kick, DrumInstrument.Snare, DrumInstrument.Kick, DrumInstrument.Snare]);
        result.Unmapped.ShouldBeEmpty();
    }

    [Fact]
    public void Toms_are_assigned_by_pitch_per_file()
    {
        // A 48 / 45 / 43 kit and a 50 / 47 / 43 kit both give Tom 1, Tom 2 and the floor tom.
        GeneralMidiDrums.TomVoices([48, 45, 43]).Where(t => t.Key is 48 or 45 or 43).Select(t => (t.Key, t.Value.Instrument)).ShouldBe(
            [(48, DrumInstrument.Tom1), (45, DrumInstrument.Tom2), (43, DrumInstrument.FloorTom)], ignoreOrder: true);
        GeneralMidiDrums.TomVoices([50, 47, 41])[47].Instrument.ShouldBe(DrumInstrument.Tom2);
        GeneralMidiDrums.Sound(46)!.Articulation.ShouldBe(Articulation.Open);
        GeneralMidiDrums.Sound(64).ShouldBeNull(); // conga
        GeneralMidiDrums.Name(64).ShouldBe("Low Conga");
        GeneralMidiDrums.GuitarProSound(92)!.Articulation.ShouldBe(Articulation.HalfOpen); // Guitar Pro's own ids (GPX)
        GeneralMidiDrums.GuitarProSound(97).ShouldBe(new DrumSound(DrumInstrument.Crash1, Articulation: Articulation.Choke));
    }

    [Fact]
    public void The_owners_drum_tracks_all_convert()
    {
        var dir = Path.Combine(Root, "testdata", "private");
        var files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir).Where(FileImport.CanRead).ToList() : [];
        Assert.SkipWhen(files.Count == 0, "No private test files.");
        foreach (var path in files)
        {
            var file = FileImport.Read(File.ReadAllBytes(path), path);
            if (file.DrumTrack is not { } track)
                continue;
            var result = file.ToSong(track);
            result.Song.Validate().ShouldBeEmpty(Path.GetFileName(path));
            result.Song.Measures.Sum(m => m.Notes.Count).ShouldBeGreaterThan(0, Path.GetFileName(path));
            TestContext.Current.TestOutputHelper!.WriteLine($"{Path.GetFileName(path)}: {result.Song.Measures.Sum(m => m.Notes.Count)} notes, " +
                $"unmapped {string.Join(", ", result.Unmapped.Select(u => $"{u.Name} ×{u.Notes}"))}; assigned {string.Join(", ", result.Assigned.Select(a => $"{a.Name} ×{a.Notes} → {a.Sound?.Instrument.ToString() ?? "ignored"}"))}");
        }
    }
}
