using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Import;

/// <summary>The grid MIDI notes are quantized to (#35). Auto takes the nearer of 1/32 and 1/16-triplet steps.</summary>
public enum QuantizeGrid
{
    Auto,
    ThirtySecond,
    Sixteenth,
    Eighth,
    SixteenthTriplet,
    EighthTriplet,
}

/// <summary>
/// MIDI files (.mid, #35): every (track, channel) pair with notes is a track to choose; channel 10 marks the drums. The chosen
/// track's note-ons are quantized onto the bar grid (time signature events), mapped like General MIDI drums (#36), and get
/// ghost / accent from their velocity. Tempo changes and marker events (sections) are kept.
/// </summary>
internal static class MidiImport
{
    /// <summary>Velocities below this are ghost notes, from <see cref="AccentFrom"/> on accents (MIDI drum parts mostly sit at 90–110).</summary>
    public const int GhostBelow = 50;

    public const int AccentFrom = 115;

    public static ImportedFile Read(byte[] data, string fileName)
    {
        MidiFileData midi;
        try
        {
            midi = MidiFileReader.Read(data);
        }
        catch (FormatException e)
        {
            throw new ImportException($"{Path.GetFileName(fileName)} could not be read: {e.Message}.", e);
        }
        var parts = midi.Tracks.SelectMany((t, i) => t.Notes.GroupBy(n => n.Channel).Select(g => (Track: i, Channel: g.Key, Notes: g.ToList()))).ToList();
        if (parts.Count == 0)
            throw new ImportException($"{Path.GetFileName(fileName)} contains no notes.");

        var tracks = parts.Select((p, i) =>
        {
            var source = midi.Tracks[p.Track];
            var name = string.IsNullOrWhiteSpace(source.Name) ? (p.Channel == 9 ? "Drums" : $"Track {p.Track + 1}") : source.Name!;
            if (parts.Count(q => q.Track == p.Track) > 1)
                name += $" (channel {p.Channel + 1})";
            return new ImportedTrack(i, name, p.Channel == 9, p.Channel, source.Programs.GetValueOrDefault(p.Channel), p.Notes.Count);
        }).ToList();
        var bars = Bars(midi);
        // In multi-track files the first track (tempo / conductor) is usually named after the song.
        var title = midi.Tracks.Count > 1 && midi.Tracks[0].Name is { Length: > 0 } first ? first : Path.GetFileNameWithoutExtension(fileName);
        return new ImportedFile(Path.GetFileName(fileName), "MIDI", data, null, (track, choices, grid) => Convert(midi, bars, parts[track].Notes, title, track, tracks, choices, grid))
        {
            Title = title,
            TempoBpm = midi.Tempos.OrderBy(t => t.Tick).FirstOrDefault(t => t.Tick == 0).Bpm is > 0 and var bpm ? bpm : 120,
            Bars = bars.Count,
            Duration = TimeSpan.FromSeconds(Seconds(midi, midi.LastTick)),
            Tracks = tracks,
            DrumTrack = tracks.Where(t => t.IsPercussion).OrderByDescending(t => t.Notes).FirstOrDefault()?.Index,
            Sections = Sections(midi, bars),
        };
    }

    // The bars of the file in its own ticks: start and time signature, up to the last event.
    internal static List<(long Start, TimeSignature Signature)> Bars(MidiFileData midi)
    {
        var signatures = midi.TimeSignatures.OrderBy(t => t.Tick).ToList();
        var bars = new List<(long, TimeSignature)>();
        long tick = 0;
        var signature = TimeSignature.FourFour;
        var next = 0;
        do
        {
            while (next < signatures.Count && signatures[next].Tick <= tick)
            {
                signature = new TimeSignature(signatures[next].Numerator, signatures[next].Denominator);
                next++;
            }
            bars.Add((tick, signature));
            tick += signature.TicksPerMeasure * midi.TicksPerQuarter / Ticks.PerQuarter;
        }
        while (tick < midi.LastTick);
        return bars;
    }

    private static double Seconds(MidiFileData midi, long tick)
    {
        double seconds = 0, bpm = 120;
        long at = 0;
        foreach (var (t, b) in midi.Tempos.OrderBy(t => t.Tick).Where(t => t.Tick < tick))
        {
            seconds += (t - at) / (double)midi.TicksPerQuarter * 60 / bpm;
            (at, bpm) = (t, b);
        }
        return seconds + (tick - at) / (double)midi.TicksPerQuarter * 60 / bpm;
    }

    internal static int BarAt(List<(long Start, TimeSignature Signature)> bars, long tick)
    {
        var index = bars.FindLastIndex(b => b.Start <= tick);
        return Math.Max(0, index);
    }

    private static List<ImportedSection> Sections(MidiFileData midi, List<(long Start, TimeSignature Signature)> bars)
    {
        var starts = midi.Markers.Where(m => m.Text.Length > 0).OrderBy(m => m.Tick).Select(m => (m.Text, Bar: BarAt(bars, m.Tick) + 1)).ToList();
        return starts.Select((s, i) => new ImportedSection(s.Text, s.Bar, i + 1 < starts.Count ? Math.Max(s.Bar, starts[i + 1].Bar - 1) : bars.Count)).ToList();
    }

    private static DrumConversion Convert(MidiFileData midi, List<(long Start, TimeSignature Signature)> bars, List<MidiNoteOn> notes, string title,
        int track, IReadOnlyList<ImportedTrack> tracks, IReadOnlyDictionary<int, DrumSound?>? choices, QuantizeGrid grid)
    {
        var resolver = new SoundResolver(choices ?? new Dictionary<int, DrumSound?>(),
            track == tracks.Where(t => t.IsPercussion).OrderByDescending(t => t.Notes).FirstOrDefault()?.Index);
        var toms = GeneralMidiDrums.TomVoices(notes.Select(n => n.Key));
        var perBar = bars.Select(_ => new List<Note>()).ToList();
        foreach (var note in notes)
        {
            if ((GeneralMidiDrums.Sound(note.Key, toms) ?? resolver.Resolve(note.Key)) is not { } sound)
                continue;
            var bar = BarAt(bars, note.Tick);
            var offset = Quantize((note.Tick - bars[bar].Start) * Ticks.PerQuarter / (double)midi.TicksPerQuarter, grid);
            if (offset >= bars[bar].Signature.TicksPerMeasure)
            {
                if (bar + 1 >= bars.Count)
                    continue;
                (bar, offset) = (bar + 1, 0); // rounded onto the next downbeat
            }
            var dynamic = note.Velocity < GhostBelow ? Dynamic.Ghost : note.Velocity >= AccentFrom ? Dynamic.Accent : Dynamic.Normal;
            perBar[bar].Add(new Note(offset, sound.Instrument, sound.Zone, dynamic, sound.Articulation));
        }

        var tempos = midi.Tempos.OrderBy(t => t.Tick).ToList();
        var measures = bars.Select((b, i) => new Measure
        {
            TimeSignature = b.Signature,
            Notes = perBar[i].DistinctBy(n => (n.Offset, n.Instrument)).ToList(),
            TempoMarks = tempos.Where(t => t.Tick > 0 && BarAt(bars, t.Tick) == i)
                .Select(t => new TempoMark(Quantize((t.Tick - b.Start) * Ticks.PerQuarter / (double)midi.TicksPerQuarter, QuantizeGrid.Sixteenth), t.Bpm))
                .Where(t => t.Offset < b.Signature.TicksPerMeasure).DistinctBy(t => t.Offset).ToList(),
        }).ToList();
        var sections = Sections(midi, bars);
        var song = new Song
        {
            Metadata = new SongMetadata(title),
            InitialTempoBpm = tempos.FirstOrDefault(t => t.Tick == 0).Bpm is > 0 and var bpm ? bpm : 120,
            Measures = measures,
            Sections = sections.Select(s => new Section(s.Name, s.FirstBar - 1, s.LastBar - 1)).ToList(),
        };
        return new DrumConversion(song, resolver.Unmapped, resolver.Ignored, resolver.Assigned);
    }

    /// <summary>Rounds an offset (Core ticks) onto the grid; Auto takes the nearer of the 1/32 and 1/16-triplet steps (binary on a tie).</summary>
    public static long Quantize(double offset, QuantizeGrid grid)
    {
        static long To(double value, long step) => (long)Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
        return grid switch
        {
            QuantizeGrid.ThirtySecond => To(offset, Ticks.PerQuarter / 8),
            QuantizeGrid.Sixteenth => To(offset, Ticks.PerQuarter / 4),
            QuantizeGrid.Eighth => To(offset, Ticks.PerQuarter / 2),
            QuantizeGrid.SixteenthTriplet => To(offset, Ticks.PerQuarter / 6),
            QuantizeGrid.EighthTriplet => To(offset, Ticks.PerQuarter / 3),
            _ => To(offset, Ticks.PerQuarter / 8) is var binary && To(offset, Ticks.PerQuarter / 6) is var triplet
                 && Math.Abs(triplet - offset) < Math.Abs(binary - offset) ? triplet : To(offset, Ticks.PerQuarter / 8),
        };
    }
}
