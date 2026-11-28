using Drumpilot.Core.Music;
using Drumpilot.Notation.Import;

namespace Drumpilot.Notation.Tests;

/// <summary>#35: MIDI files with drum track selection and quantization.</summary>
public class MidiImportTests
{
    internal const int Ppq = 480;

    // A minimal Standard MIDI File writer for the tests: format 1, tracks of (delta-sorted) events.
    internal static byte[] Smf(params List<(long Tick, byte[] Event)>[] tracks)
    {
        var bytes = new List<byte>();
        void Int(int value, int size)
        {
            for (var i = size - 1; i >= 0; i--)
                bytes.Add((byte)(value >> (8 * i)));
        }
        bytes.AddRange("MThd"u8.ToArray());
        Int(6, 4);
        Int(1, 2);
        Int(tracks.Length, 2);
        Int(Ppq, 2);
        foreach (var track in tracks)
        {
            var body = new List<byte>();
            long last = 0;
            foreach (var (tick, e) in track.OrderBy(e => e.Tick).Append((track.Max(e => e.Tick), new byte[] { 0xFF, 0x2F, 0 })))
            {
                var delta = tick - last;
                last = tick;
                var vlq = new Stack<byte>();
                vlq.Push((byte)(delta & 0x7F));
                while ((delta >>= 7) > 0)
                    vlq.Push((byte)(0x80 | (delta & 0x7F)));
                body.AddRange(vlq);
                body.AddRange(e);
            }
            bytes.AddRange("MTrk"u8.ToArray());
            Int(body.Count, 4);
            bytes.AddRange(body);
        }
        return bytes.ToArray();
    }

    private static (long, byte[]) Meta(long tick, byte type, byte[] data) => (tick, [0xFF, type, (byte)data.Length, .. data]);
    private static (long, byte[]) Text(long tick, byte type, string text) => Meta(tick, type, System.Text.Encoding.ASCII.GetBytes(text));
    private static (long, byte[]) Hit(long tick, int key, int velocity = 100, int channel = 9) => (tick, [(byte)(0x90 | channel), (byte)key, (byte)velocity]);

    private static byte[] Song()
    {
        const long Bar = 4 * Ppq;
        List<(long, byte[])> conductor =
        [
            Text(0, 0x03, "MIDI Test"),
            Meta(0, 0x51, [0x09, 0x27, 0xC0]), // 600 000 µs per quarter = 100 BPM
            Meta(0, 0x58, [4, 2, 24, 8]), // 4/4
            Text(0, 0x06, "Intro"),
            Text(Bar, 0x06, "Verse"),
        ];
        List<(long, byte[])> drums =
        [
            Text(0, 0x03, "Drums"),
            Hit(0, 36),
            Hit(0, 42, 40), // ghost
            Hit(Ppq + 10, 38, 120), // a little late, accented
            Hit(2 * Ppq, 36),
            Hit(3 * Ppq - 5, 38), // a little early
            Hit(Bar, 63), // a conga: no voice, no default
            Hit(Bar + Ppq / 3, 42), // a triplet eighth
            Hit(Bar + 2 * Ppq, 69), // cabasa → open hi-hat in the main drum track
        ];
        List<(long, byte[])> bass = [Text(0, 0x03, "Bass"), (0, [0xC0, 33]), Hit(0, 40, 90, channel: 0), Hit(Bar, 43, 90, channel: 0)];
        return Smf(conductor, drums, bass);
    }

    [Fact]
    public void Tracks_metadata_and_sections_come_from_the_file()
    {
        var file = FileImport.Read(Song(), "test.mid");
        (file.Format, file.FormatKey, file.Title, file.TempoBpm, file.Bars).ShouldBe(("MIDI", "mid", "MIDI Test", 100.0, 2));
        file.Tracks.Select(t => (t.Name, t.IsPercussion, t.Program)).ShouldBe([("Drums", true, 0), ("Bass", false, 33)]);
        file.DrumTrack.ShouldBe(0);
        file.Sections.ShouldBe([new ImportedSection("Intro", 1, 1), new ImportedSection("Verse", 2, 2)]);
        file.CanQuantize.ShouldBeTrue();
    }

    [Fact]
    public void Drum_notes_are_quantized_mapped_and_get_their_dynamics_from_velocity()
    {
        var result = FileImport.Read(Song(), "test.mid").ToSong(0);
        var song = result.Song;
        song.InitialTempoBpm.ShouldBe(100);
        song.Measures[0].Notes.Select(n => (n.Offset, n.Instrument, n.Dynamic)).ShouldBe([
            (0L, DrumInstrument.HiHat, Dynamic.Ghost), (0L, DrumInstrument.Kick, Dynamic.Normal),
            (960L, DrumInstrument.Snare, Dynamic.Accent), (1920L, DrumInstrument.Kick, Dynamic.Normal), (2880L, DrumInstrument.Snare, Dynamic.Normal),
        ], ignoreOrder: true);
        song.Measures[1].Notes.Select(n => (n.Offset, n.Instrument, n.Articulation)).ShouldBe([
            (320L, DrumInstrument.HiHat, Articulation.None), // auto: the triplet grid fits better than 1/32
            (1920L, DrumInstrument.HiHat, Articulation.Open), // cabasa default
        ]);
        result.Unmapped.ShouldBe([new UnmappedSound(63, "Open Hi Conga", 1)]);
        song.Sections.ShouldBe([new Section("Intro", 0, 0), new Section("Verse", 1, 1)]);
        song.Validate().ShouldBeEmpty();
    }

    [Fact]
    public void A_choice_beats_the_default_and_is_listed_with_its_voice()
    {
        // #122: a remembered "ignore" for the cabasa wins over its open hi-hat default.
        var result = FileImport.Read(Song(), "test.mid").ToSong(0, new Dictionary<int, DrumSound?> { [69] = null });
        result.Song.Measures[1].Notes.ShouldNotContain(n => n.Articulation == Articulation.Open);
        result.Assigned.ShouldBe([new AssignedSound(69, "Cabasa", 1, null)]);
    }

    [Fact]
    public void A_coarser_grid_can_be_chosen()
    {
        var song = FileImport.Read(Song(), "test.mid").ToSong(0, grid: QuantizeGrid.Eighth).Song;
        song.Measures[1].Notes[0].Offset.ShouldBe(480); // the triplet eighth snaps to the eighth
        MidiImport.Quantize(130, QuantizeGrid.Auto).ShouldBe(120);
        MidiImport.Quantize(155, QuantizeGrid.Auto).ShouldBe(160);
        MidiImport.Quantize(130, QuantizeGrid.Sixteenth).ShouldBe(240);
    }

    [Fact]
    public void Broken_midi_files_give_a_readable_error()
    {
        Should.Throw<ImportException>(() => FileImport.Read("MThd"u8.ToArray(), "broken.mid")).Message.ShouldStartWith("broken.mid could not be read");
        Should.Throw<ImportException>(() => FileImport.Read(Smf([Text(0, 0x03, "Empty")]), "empty.mid")).Message.ShouldContain("no notes");
    }
}
