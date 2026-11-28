using Drumpilot.Core.Music;
using Drumpilot.Notation.Import;

namespace Drumpilot.Notation.Tests;

/// <summary>#62: the other instruments of an imported song, laid on the drums' timeline.</summary>
public class ArrangementTests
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

    private const long Bar = 4 * Ticks.PerQuarter;

    [Fact]
    public void The_piano_of_a_MusicXML_file_plays_with_the_repeats_of_the_drums()
    {
        var data = File.ReadAllBytes(Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml"));
        var arrangement = Arrangement.Read(data, "drums-and-piano.musicxml")!;
        arrangement.Tracks.Select(t => t.Name).ShouldBe(["Piano"]); // the drums play from the song

        // Bars 1–2 repeated: the piano's C (bar 1) and G (bar 2) twice.
        var song = new Song
        {
            Metadata = new SongMetadata("t"),
            Measures = [new Measure { RepeatStart = true }, new Measure { RepeatCount = 2 }],
        };
        var events = arrangement.Events(new Timeline(song));
        events.Select(e => (e.Tick, e.Key)).ShouldBe([(0L, 60), (Bar, 67), (2 * Bar, 60), (3 * Bar, 67)]);
        events[0].Length.ShouldBe(Bar); // a whole note
        arrangement.Events(new Timeline(song), new HashSet<int>()).ShouldBeEmpty(); // muted
        arrangement.ToMidi(new Timeline(song), new Timeline(song).TempoMap).ShouldNotBeNull();
    }

    [Fact]
    public void A_note_does_not_hang_over_a_jump()
    {
        var data = File.ReadAllBytes(Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml"));
        var arrangement = Arrangement.Read(data, "drums-and-piano.musicxml")!;
        // Bar 2 played alone, then bar 1 again: the G of bar 2 is cut where bar 1 starts over (it is not the bar after it).
        var song = new Song { Metadata = new SongMetadata("t"), Measures = [new Measure { RepeatStart = true }, new Measure { RepeatCount = 2 }] };
        var events = arrangement.Events(new Timeline(song));
        events.Single(e => e.Tick == Bar).Length.ShouldBe(Bar);
    }

    [Fact]
    public void A_song_that_starts_later_in_the_file_gets_the_bars_from_there()
    {
        // The import left out the first bar (no drums in it): the song's bar 1 is the file's bar 2.
        var data = File.ReadAllBytes(Path.Combine(Root, "testdata", "public", "import", "drums-and-piano.musicxml"));
        var arrangement = Arrangement.Read(data, "drums-and-piano.musicxml")!;
        var song = new Song { Metadata = new SongMetadata("t"), Measures = [new Measure()] };
        (arrangement.SourceBars, arrangement.FirstBarOf(song)).ShouldBe((2, 1));
        arrangement.Events(new Timeline(song), firstBar: arrangement.FirstBarOf(song)).Select(e => (e.Tick, e.Key)).ShouldBe([(0L, 67)]);
    }

    [Fact]
    public void The_melodic_channels_of_a_MIDI_file_play_and_its_drums_not()
    {
        var ppq = MidiImportTests.Ppq;
        byte[] On(int channel, int key) => [(byte)(0x90 | channel), (byte)key, 100];
        byte[] Off(int channel, int key) => [(byte)(0x80 | channel), (byte)key, 0];
        var data = MidiImportTests.Smf(
            [(0, [0xFF, 0x03, 4, (byte)'B', (byte)'a', (byte)'s', (byte)'s']), (0, [0xC0, 33]), (0, On(0, 40)), (ppq * 2, Off(0, 40)), (ppq * 2, On(0, 43)), (ppq * 4, Off(0, 43))],
            [(0, On(9, 36)), (ppq, On(9, 38))]);
        var arrangement = Arrangement.Read(data, "song.mid")!;
        arrangement.Tracks.ShouldHaveSingleItem().ShouldSatisfyAllConditions(t => t.Name.ShouldBe("Bass"), t => t.Program.ShouldBe(33), t => t.Notes.ShouldBe(2));
        var song = new Song { Metadata = new SongMetadata("t"), Measures = [new Measure(), new Measure()] };
        arrangement.Events(new Timeline(song)).Select(e => (e.Tick, e.Length, e.Key)).ShouldBe([(0L, 2L * Ticks.PerQuarter, 40), (2L * Ticks.PerQuarter, 2L * Ticks.PerQuarter, 43)]);
    }

    [Fact]
    public void A_file_without_other_instruments_has_no_arrangement()
    {
        var data = MidiImportTests.Smf([(0, [0x99, 36, 100])]);
        Arrangement.Read(data, "drums.mid").ShouldBeNull();
        Arrangement.Read([1, 2, 3], "broken.gp5").ShouldBeNull();
    }
}
