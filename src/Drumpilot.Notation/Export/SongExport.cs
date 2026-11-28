
using Drumpilot.Core.Music;
using Uint8Array = AlphaTab.Core.EcmaScript.Uint8Array;

namespace Drumpilot.Notation.Export;

/// <summary>The formats a library item can be exported to (#80, MusicXML #177; PDF #178 follows).</summary>
public enum ExportFormat
{
    GuitarPro,
    Midi,
    MusicXml,
}

/// <summary>
/// A song as a file for other programs (#80). Only the drums: an imported song's other instruments are not part of it.
/// <list type="bullet">
/// <item><b>Guitar Pro</b> (.gp, GP7): through <see cref="ScoreConverter"/> and alphaTab's exporter, so it is the notation as
/// written: articulations named as Drumpilot's import reads them back ("HiHat Default Open"), ghosts and accents, flams, drags
/// and buzz rolls, sticking as the beat's text, triplets, time signatures, tempo changes, sections, repeats, endings and jumps.</item>
/// <item><b>MIDI</b> (.mid): a General MIDI drum track on channel 10 in the play order (repeats and jumps written out), with the
/// tempo map, the time signatures and the sections as markers. One note per hit, its velocity from the dynamic as in playback;
/// flams, drags and buzz rolls are not written out as extra notes, which MIDI cannot tell from hits of their own.</item>
/// </list>
/// </summary>
public static class SongExport
{
    public const int DrumChannel = 9;
    private const long NoteLength = Ticks.PerQuarter / 4;

    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.GuitarPro => ".gp",
        ExportFormat.Midi => ".mid",
        ExportFormat.MusicXml => ".musicxml",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static byte[] Export(Song song, ExportFormat format) => format switch
    {
        ExportFormat.GuitarPro => GuitarPro(song),
        ExportFormat.Midi => Midi(song),
        ExportFormat.MusicXml => MusicXmlExport.Export(song),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>A file name for the song: its title without the characters Windows does not allow.</summary>
    public static string FileName(Song song, ExportFormat format)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(song.Metadata.Title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return (name.Length == 0 ? "Song" : name) + Extension(format);
    }

    public static byte[] GuitarPro(Song song)
    {
        lock (NotationRenderer.AlphaTabSync)
        {
            var settings = new AlphaTab.Settings();
            var score = ScoreConverter.Convert(song, DrumKitLayout.Weinberg, settings, export: true).Score;
            return Bytes(new AlphaTab.Exporter.Gp7Exporter().Export(score, settings));
        }
    }

    /// <summary>A Standard MIDI File, format 0: one track with the name, tempos, time signatures, section markers and the notes.</summary>
    public static byte[] Midi(Song song)
    {
        var timeline = new Timeline(song);
        var kit = DrumKitLayout.Weinberg;
        // (tick, order at the same tick, bytes after the delta time): meta events first, note-offs before note-ons.
        var events = new List<(long Tick, int Order, byte[] Data)>();
        void Meta(long tick, byte type, byte[] data) => events.Add((tick, 0, [0xFF, type, .. VariableLength(data.Length), .. data]));
        Meta(0, 0x03, System.Text.Encoding.UTF8.GetBytes(song.Metadata.Title));
        foreach (var change in timeline.TempoMap.Changes)
        {
            var micros = (int)Math.Round(60_000_000 / change.Bpm);
            Meta(change.Tick, 0x51, [(byte)(micros >> 16), (byte)(micros >> 8), (byte)micros]);
        }
        TimeSignature? last = null;
        foreach (var bar in timeline.Measures)
        {
            var signature = song.Measures[bar.WrittenIndex].TimeSignature;
            if (signature != last)
                Meta(bar.StartTick, 0x58, [(byte)signature.Numerator, (byte)Math.Log2(signature.Denominator), 24, 8]);
            last = signature;
            if (song.Sections.FirstOrDefault(s => s.FirstMeasure == bar.WrittenIndex) is { } section)
                Meta(bar.StartTick, 0x06, System.Text.Encoding.UTF8.GetBytes(section.Name));
        }
        events.Add((0, 1, [0xC0 | DrumChannel, 0]));
        foreach (var timed in timeline.Notes())
        {
            var key = (byte)kit.Glyphs[kit.ArticulationIndex(timed.Note)].MidiNote;
            events.Add((timed.Tick, 3, [0x90 | DrumChannel, key, (byte)Velocity(timed.Note.Dynamic)]));
            events.Add((timed.Tick + NoteLength, 2, [0x80 | DrumChannel, key, 0]));
        }

        var track = new List<byte>();
        long at = 0;
        foreach (var (tick, _, data) in events.OrderBy(e => e.Tick).ThenBy(e => e.Order))
        {
            track.AddRange(VariableLength(tick - at));
            track.AddRange(data);
            at = tick;
        }
        track.AddRange(VariableLength(Math.Max(0, timeline.TotalTicks - at)));
        track.AddRange([0xFF, 0x2F, 0x00]); // end of track: the end of the last bar, so the import gets every bar

        var file = new List<byte>();
        file.AddRange("MThd"u8.ToArray());
        file.AddRange(BigEndian(6, 4));
        file.AddRange(BigEndian(0, 2)); // format 0
        file.AddRange(BigEndian(1, 2));
        file.AddRange(BigEndian(Ticks.PerQuarter, 2));
        file.AddRange("MTrk"u8.ToArray());
        file.AddRange(BigEndian(track.Count, 4));
        file.AddRange(track);
        return [.. file];
    }

    private static byte[] BigEndian(long value, int bytes) => [.. Enumerable.Range(0, bytes).Select(i => (byte)(value >> (8 * (bytes - 1 - i))))];

    private static byte[] VariableLength(long value)
    {
        var result = new List<byte> { (byte)(value & 0x7F) };
        while ((value >>= 7) > 0)
            result.Insert(0, (byte)(0x80 | (value & 0x7F)));
        return [.. result];
    }

    /// <summary>The velocity of a dynamic, as the drum playback sounds it (and the MIDI import reads it back: ghost below 50, accent from 115).</summary>
    public static int Velocity(Dynamic dynamic) => dynamic switch
    {
        Dynamic.Ghost => 45,
        Dynamic.Accent => 122,
        _ => 92,
    };

    private static byte[] Bytes(Uint8Array data) => data.Buffer.Raw.AsSpan((int)data.ByteOffset, (int)data.Length).ToArray();
}
