using Drumpilot.Core.Music;
using Drumpilot.Notation.Export;
using Drumpilot.Notation.Import;

namespace Drumpilot.Notation.Tests;

/// <summary>#80: a song exported to Guitar Pro or MIDI and imported again is the same song, as far as the format carries it.</summary>
public class SongExportTests
{
    private const long Q = Ticks.PerQuarter, E = Q / 2;

    // Repeats with two endings, a 3/4 bar with a tempo change, a section per part.
    private static Song Structured() => new()
    {
        Metadata = new SongMetadata("Structure", "Drumpilot"),
        InitialTempoBpm = 96,
        Measures =
        [
            SampleSongs.Groove() with { RepeatStart = true },
            SampleSongs.Groove() with { Volta = [1], RepeatCount = 2 },
            SampleSongs.Groove() with { Volta = [2] },
            new Measure
            {
                TimeSignature = new TimeSignature(3, 4),
                TempoMarks = [new TempoMark(Q, 120)],
                Notes = [new Note(0, DrumInstrument.Crash1, Dynamic: Dynamic.Accent), new Note(0, DrumInstrument.Kick), new Note(Q, DrumInstrument.Snare, Dynamic: Dynamic.Ghost)],
            },
        ],
        Sections = [new Section("Verse", 0, 2), new Section("Out", 3, 3)],
    };

    private static Song Import(byte[] data, string fileName)
    {
        var file = FileImport.Read(data, fileName);
        return file.ToSong(file.DrumTrack ?? 0).Song;
    }

    private static List<Note> Sorted(Measure m) => [.. m.Notes.OrderBy(n => n.Offset).ThenBy(n => n.Instrument).ThenBy(n => n.Zone)];

    private static void ShouldMatch(Song actual, Song expected)
    {
        actual.Measures.Count.ShouldBe(expected.Measures.Count);
        for (var i = 0; i < expected.Measures.Count; i++)
        {
            var (a, e) = (actual.Measures[i], expected.Measures[i]);
            a.TimeSignature.ShouldBe(e.TimeSignature, $"bar {i + 1}");
            Sorted(a).ShouldBe(Sorted(e), $"bar {i + 1}");
            a.TempoMarks.ShouldBe(e.TempoMarks, $"bar {i + 1}");
            (a.RepeatStart, a.RepeatCount).ShouldBe((e.RepeatStart, e.RepeatCount), $"bar {i + 1}");
            (a.Volta ?? []).ShouldBe(e.Volta ?? [], $"bar {i + 1}");
        }
        actual.Sections.ShouldBe(expected.Sections);
        actual.InitialTempoBpm.ShouldBe(expected.InitialTempoBpm);
    }

    [Fact]
    public void Guitar_pro_carries_every_symbol_and_the_structure()
    {
        foreach (var song in new[] { SampleSongs.AllSymbols(), Structured() })
        {
            var data = SongExport.Export(song, ExportFormat.GuitarPro);
            var back = Import(data, SongExport.FileName(song, ExportFormat.GuitarPro));
            ShouldMatch(back, song);
            (back.Metadata.Title, back.Metadata.Artist).ShouldBe((song.Metadata.Title, song.Metadata.Artist));
        }
    }

    // Segno, coda, Fine and the jumps to them.
    private static Song Jumps() => new()
    {
        Metadata = new SongMetadata("Jumps"),
        Measures =
        [
            SampleSongs.Groove() with { Marker = Marker.Segno },
            SampleSongs.Groove() with { Jump = Jump.ToCoda },
            SampleSongs.Groove() with { Marker = Marker.Fine },
            SampleSongs.Groove() with { Jump = Jump.DalSegnoAlCoda },
            SampleSongs.Groove() with { Marker = Marker.Coda },
        ],
    };

    [Fact]
    public void Musicxml_carries_every_symbol_and_the_structure()
    {
        // #177: read back through alphaTab's MusicXML importer and the instrument names of the file.
        foreach (var song in new[] { SampleSongs.AllSymbols(), Structured(), Jumps() })
        {
            var data = SongExport.Export(song, ExportFormat.MusicXml);
            var back = Import(data, SongExport.FileName(song, ExportFormat.MusicXml));
            ShouldMatch(back, song);
            back.Measures.Select(m => (m.Marker, m.Jump)).ShouldBe(song.Measures.Select(m => (m.Marker, m.Jump)));
            (back.Metadata.Title, back.Metadata.Artist).ShouldBe((song.Metadata.Title, song.Metadata.Artist));
        }
    }

    [Fact]
    public void Musicxml_is_a_percussion_part_other_programs_can_read()
    {
        var xml = System.Xml.Linq.XDocument.Parse(System.Text.Encoding.UTF8.GetString(SongExport.Export(SampleSongs.AllSymbols(), ExportFormat.MusicXml)));
        var part = xml.Root!.Element("part")!;
        part.Element("measure")!.Element("attributes")!.Element("clef")!.Element("sign")!.Value.ShouldBe("percussion");
        // The snare on the middle space (C5), the kick on the bottom space (F4), the hi-hat above the staff with an x.
        var notes = part.Descendants("note").Where(n => n.Element("unpitched") is not null && n.Element("grace") is null).ToList();
        string Position(System.Xml.Linq.XElement n) => n.Element("unpitched")!.Element("display-step")!.Value + n.Element("unpitched")!.Element("display-octave")!.Value;
        string Instrument(System.Xml.Linq.XElement n) => xml.Descendants("score-instrument").Single(i => i.Attribute("id")!.Value == n.Element("instrument")!.Attribute("id")!.Value).Element("instrument-name")!.Value;
        notes.Where(n => Instrument(n) == "Snare Default").Select(Position).Distinct().ShouldBe(["C5"]);
        notes.Where(n => Instrument(n) == "Kick Default").Select(Position).Distinct().ShouldBe(["F4"]);
        notes.Where(n => Instrument(n) == "HiHat Default").Select(n => (Position(n), n.Element("notehead")!.Value)).Distinct().ShouldBe([("G5", "x")]);
        // General MIDI keys are 1-based in MusicXML; ghosts in parentheses; the paradiddle's sticking as words.
        xml.Descendants("midi-instrument").Select(m => m.Element("midi-unpitched")!.Value).ShouldContain("39"); // snare 38
        notes.Count(n => n.Element("notehead")?.Attribute("parentheses")?.Value == "yes").ShouldBe(12);
        part.Element("measure")!.Descendants("words").Select(w => w.Value).ShouldBe([.. "RLRRLRLLRLRRLRLL".Select(c => c.ToString())]);
    }

    [Fact]
    public void Guitar_pro_keeps_sticking_per_beat_but_cannot_tell_mixed_hands_apart()
    {
        // Hi-hat R with snare L on one beat is drawn "RL": the file says that, the import cannot say which note had which hand.
        var song = new Song
        {
            Metadata = new SongMetadata("Hands"),
            Measures = [new Measure
            {
                Notes =
                [
                    new Note(0, DrumInstrument.HiHat, Sticking: Sticking.Right), new Note(0, DrumInstrument.Kick),
                    new Note(Q, DrumInstrument.HiHat, Sticking: Sticking.Right), new Note(Q, DrumInstrument.Snare, Sticking: Sticking.Left),
                ],
            }],
        };
        var back = Import(SongExport.GuitarPro(song), "hands.gp").Measures[0].Notes;
        back.Single(n => n is { Offset: 0, Instrument: DrumInstrument.HiHat }).Sticking.ShouldBe(Sticking.Right);
        back.Single(n => n.Instrument == DrumInstrument.Kick).Sticking.ShouldBe(Sticking.None); // feet get no sticking
        back.Where(n => n.Offset == Q).ShouldAllBe(n => n.Sticking == Sticking.None);
    }

    [Fact]
    public void Midi_carries_the_notes_with_their_dynamics_tempo_metre_and_sections()
    {
        // Without what MIDI cannot carry: sticking, ornaments, repeats (written out instead, see below).
        var song = new Song
        {
            Metadata = new SongMetadata("Groove Test"),
            InitialTempoBpm = 100,
            Measures =
            [
                new Measure
                {
                    Notes =
                    [
                        .. Enumerable.Range(0, 8).Select(i => new Note(i * E, DrumInstrument.HiHat, Dynamic: i % 2 == 0 ? Dynamic.Accent : Dynamic.Ghost,
                            Articulation: i == 7 ? Articulation.Open : Articulation.None)),
                        new Note(Q, DrumInstrument.Snare, Zone.Rim), new Note(3 * Q, DrumInstrument.Snare, Zone.CrossStick),
                        new Note(0, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Kick),
                    ],
                },
                new Measure
                {
                    TimeSignature = new TimeSignature(3, 4),
                    TempoMarks = [new TempoMark(Q, 140)],
                    Notes = [new Note(0, DrumInstrument.Crash1), new Note(0, DrumInstrument.Kick), new Note(Q, DrumInstrument.Ride, Zone.Bell), new Note(2 * Q, DrumInstrument.FloorTom)],
                },
            ],
            Sections = [new Section("A", 0, 0), new Section("B", 1, 1)],
        };
        var data = SongExport.Midi(song);
        var file = FileImport.Read(data, "Groove Test.mid");
        file.Tracks.ShouldHaveSingleItem().IsPercussion.ShouldBeTrue(); // channel 10
        file.Title.ShouldBe("Groove Test");
        ShouldMatch(file.ToSong(file.DrumTrack!.Value).Song, song);
    }

    [Fact]
    public void Midi_writes_repeats_out_in_the_play_order()
    {
        var song = Structured();
        var back = Import(SongExport.Midi(song), "structure.mid");
        // Bars 1, 2 (first ending), 1, 3 (second ending), 4.
        back.Measures.Count.ShouldBe(5);
        back.Measures.Select(m => m.TimeSignature.Numerator).ShouldBe([4, 4, 4, 4, 3]);
        Sorted(back.Measures[2]).ShouldBe(Sorted(song.Measures[0] with { RepeatStart = false }));
        back.Sections.Select(s => (s.Name, s.FirstMeasure)).ShouldBe([("Verse", 0), ("Verse", 2), ("Out", 4)]);
    }

    [Fact]
    public void Velocities_follow_the_dynamics_as_in_playback()
    {
        // The MIDI import reads ghosts below 50 and accents from 115.
        SongExport.Velocity(Dynamic.Ghost).ShouldBeLessThan(50);
        SongExport.Velocity(Dynamic.Normal).ShouldBeInRange(50, 114);
        SongExport.Velocity(Dynamic.Accent).ShouldBeGreaterThanOrEqualTo(115);
    }

    [Fact]
    public void The_file_name_is_the_title_without_forbidden_characters()
    {
        var song = new Song { Metadata = new SongMetadata("AC/DC: Back in Black?"), Measures = [new Measure()] };
        SongExport.FileName(song, ExportFormat.GuitarPro).ShouldBe("AC_DC_ Back in Black_.gp");
        SongExport.FileName(song with { Metadata = new SongMetadata("  ") }, ExportFormat.Midi).ShouldBe("Song.mid");
    }
}
