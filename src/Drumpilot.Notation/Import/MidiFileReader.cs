namespace Drumpilot.Notation.Import;

/// <summary>A note-on in a Standard MIDI File (ticks of the file's resolution) and how long it sounds until its note-off (#62).</summary>
internal readonly record struct MidiNoteOn(long Tick, int Channel, int Key, int Velocity, long Length = 0);

/// <summary>One track (chunk) of a Standard MIDI File.</summary>
internal sealed class MidiTrackData
{
    public string? Name { get; set; }
    public List<MidiNoteOn> Notes { get; } = [];

    /// <summary>The first program change per channel.</summary>
    public Dictionary<int, int> Programs { get; } = [];
}

/// <summary>A parsed Standard MIDI File: resolution, tracks, and the tempo, time signature and marker events of all tracks.</summary>
internal sealed class MidiFileData
{
    public int TicksPerQuarter { get; init; }
    public List<MidiTrackData> Tracks { get; } = [];
    public List<(long Tick, double Bpm)> Tempos { get; } = [];
    public List<(long Tick, int Numerator, int Denominator)> TimeSignatures { get; } = [];
    public List<(long Tick, string Text)> Markers { get; } = [];
    public long LastTick { get; set; }
}

/// <summary>
/// Reads Standard MIDI Files (format 0 and 1, #35): note-ons, program changes, track names, tempo, time signature and marker meta
/// events. Everything else is skipped. alphaTab does not import MIDI, so this is Drumpilot's own small reader.
/// </summary>
internal static class MidiFileReader
{
    public static MidiFileData Read(byte[] data)
    {
        var r = new Reader(data);
        if (r.Text(4) != "MThd")
            throw new FormatException("not a Standard MIDI File");
        var headerLength = r.Int32();
        var format = r.Int16();
        var trackCount = r.Int16();
        var division = r.Int16();
        r.Skip(headerLength - 6);
        if (format > 1)
            throw new FormatException($"MIDI format {format} is not supported");
        if ((division & 0x8000) != 0)
            throw new FormatException("SMPTE time division is not supported");
        var file = new MidiFileData { TicksPerQuarter = division };
        for (var t = 0; t < trackCount && !r.AtEnd; t++)
        {
            var id = r.Text(4);
            var length = r.Int32();
            var end = r.Position + length;
            if (id == "MTrk")
                file.Tracks.Add(ReadTrack(r, end, file));
            r.Position = end;
        }
        return file;
    }

    private static MidiTrackData ReadTrack(Reader r, int end, MidiFileData file)
    {
        var track = new MidiTrackData();
        var open = new Dictionary<(int Channel, int Key), int>(); // note-ons waiting for their note-off (#62: the length of other instruments)
        long tick = 0;
        var status = 0;
        while (r.Position < end)
        {
            tick += r.VarInt();
            int b = r.Byte();
            if (b < 0x80)
            {
                r.Position--; // running status: the byte is the first data byte
                b = status;
            }
            else if (b < 0xF0)
                status = b;
            switch (b & 0xF0)
            {
                case 0x90:
                    var key = r.Byte();
                    var velocity = r.Byte();
                    if (velocity > 0)
                    {
                        Close(track, open, b & 0x0F, key, tick);
                        open[(b & 0x0F, key)] = track.Notes.Count;
                        track.Notes.Add(new MidiNoteOn(tick, b & 0x0F, key, velocity));
                    }
                    else
                        Close(track, open, b & 0x0F, key, tick);
                    break;
                case 0x80:
                    Close(track, open, b & 0x0F, r.Byte(), tick);
                    r.Skip(1);
                    break;
                case 0xA0 or 0xB0 or 0xE0:
                    r.Skip(2);
                    break;
                case 0xC0:
                    track.Programs.TryAdd(b & 0x0F, r.Byte());
                    break;
                case 0xD0:
                    r.Skip(1);
                    break;
                case 0xF0 when b == 0xFF:
                    var type = r.Byte();
                    var length = (int)r.VarInt();
                    var payload = r.Bytes(length);
                    switch (type)
                    {
                        case 0x03 when track.Name is null:
                            track.Name = System.Text.Encoding.Latin1.GetString(payload).Trim('\0', ' ');
                            break;
                        case 0x06:
                            file.Markers.Add((tick, System.Text.Encoding.Latin1.GetString(payload).Trim('\0', ' ')));
                            break;
                        case 0x51 when length == 3:
                            var microseconds = (payload[0] << 16) | (payload[1] << 8) | payload[2];
                            if (microseconds > 0)
                                file.Tempos.Add((tick, Math.Round(60_000_000.0 / microseconds, 2))); // whole µs per quarter: 140 BPM comes back as 140.00014
                            break;
                        case 0x58 when length >= 2:
                            file.TimeSignatures.Add((tick, payload[0], 1 << payload[1]));
                            break;
                    }
                    break;
                case 0xF0:
                    r.Skip((int)r.VarInt()); // sysex
                    break;
                default:
                    throw new FormatException($"unexpected byte {b:X2}");
            }
        }
        foreach (var (channel, key) in open.Keys.ToList())
            Close(track, open, channel, key, tick); // a note without a note-off sounds to the end of its track
        file.LastTick = Math.Max(file.LastTick, tick);
        return track;
    }

    private static void Close(MidiTrackData track, Dictionary<(int Channel, int Key), int> open, int channel, int key, long tick)
    {
        if (!open.Remove((channel, key), out var index))
            return;
        track.Notes[index] = track.Notes[index] with { Length = Math.Max(1, tick - track.Notes[index].Tick) };
    }

    private sealed class Reader(byte[] data)
    {
        public int Position { get; set; }
        public bool AtEnd => Position >= data.Length;

        public byte Byte() => Position < data.Length ? data[Position++] : throw new FormatException("the file ends too early");

        public byte[] Bytes(int count)
        {
            if (Position + count > data.Length)
                throw new FormatException("the file ends too early");
            var result = data.AsSpan(Position, count).ToArray();
            Position += count;
            return result;
        }

        public void Skip(int count) => Position += count;
        public string Text(int count) => System.Text.Encoding.ASCII.GetString(Bytes(count));
        public int Int16() => (Byte() << 8) | Byte();
        public int Int32() => (Byte() << 24) | (Byte() << 16) | (Byte() << 8) | Byte();

        public long VarInt()
        {
            long value = 0;
            for (var i = 0; i < 4; i++)
            {
                var b = Byte();
                value = (value << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0)
                    break;
            }
            return value;
        }
    }
}
