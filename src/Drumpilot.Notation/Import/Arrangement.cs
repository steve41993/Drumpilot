using AlphaTab;
using Uint8Array = AlphaTab.Core.EcmaScript.Uint8Array;
using AlphaTab.Importer;
using AlphaTab.Midi;
using AlphaTab.Model;
using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Import;

/// <summary>An instrument of an imported song that plays along (#62): a Guitar Pro / MusicXML track or a MIDI channel of a track.</summary>
/// <param name="Index">Its number in <see cref="Arrangement.Tracks"/>.</param>
/// <param name="Program">General MIDI program.</param>
public sealed record ArrangementTrack(int Index, string Name, int Program, int Channel, int Notes);

/// <summary>
/// The other instruments of an imported song (#62), read again from the stored original file: every track except the drums, as
/// notes per written bar. <see cref="ToMidi"/> lays them on the timeline the drums play (repeats, jumps, the practice tempo), so
/// the band and the drums stay together. Percussion tracks are left out: the drum part plays from the song itself.
/// </summary>
public sealed class Arrangement
{
    /// <summary>A note of an instrument in a bar of the file (0-based) and its tick in that bar.</summary>
    private readonly record struct BarNote(int Track, int Bar, long Tick, long Length, int Key, int Velocity);

    private readonly IReadOnlyList<BarNote> _notes;
    private readonly IReadOnlyList<(int Channel, int Program, int Volume, int Pan)> _setup;

    private Arrangement(IReadOnlyList<ArrangementTrack> tracks, IReadOnlyList<BarNote> notes, IReadOnlyList<(int, int, int, int)> setup, int bars)
    {
        Tracks = tracks;
        SourceBars = bars;
        _notes = notes;
        _setup = setup;
    }

    public IReadOnlyList<ArrangementTrack> Tracks { get; }

    /// <summary>The bars of the file.</summary>
    public int SourceBars { get; }

    /// <summary>
    /// The file's bar where the song starts: the import leaves out leading bars without drums (#38), so the song's first bar is
    /// the file's bar <c>SourceBars − song bars</c> (0 when the song has as many bars or more, e.g. bars added in the editor).
    /// </summary>
    public int FirstBarOf(Song song) => Math.Max(0, SourceBars - song.Measures.Count);

    /// <summary>Reads the instruments of a stored file; null for a file without other instruments or one that cannot be read.</summary>
    public static Arrangement? Read(byte[] data, string fileName)
    {
        try
        {
            var arrangement = Path.GetExtension(fileName).ToLowerInvariant() is ".mid" or ".midi" ? FromMidi(data) : FromScore(data);
            return arrangement.Tracks.Count == 0 ? null : arrangement;
        }
        catch (Exception e) when (e is FormatException or AlphaTabError or InvalidOperationException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }

    private static Arrangement FromScore(byte[] data)
    {
        Score score;
        lock (NotationRenderer.AlphaTabSync)
            score = ScoreLoader.LoadScoreFromBytes(new Uint8Array(data), new Settings());
        var tracks = new List<ArrangementTrack>();
        var notes = new List<BarNote>();
        var setup = new List<(int, int, int, int)>();
        foreach (var track in score.Tracks)
        {
            if (track.Staves.Any(s => s.IsPercussion) || track.PlaybackInfo.PrimaryChannel == DrumChannel)
                continue;
            var index = tracks.Count;
            var count = 0;
            foreach (var staff in track.Staves)
                foreach (var bar in staff.Bars)
                    foreach (var voice in bar.Voices)
                        foreach (var beat in voice.Beats)
                        {
                            if (beat.IsEmpty || beat.IsRest || beat.GraceType != GraceType.None)
                                continue;
                            foreach (var note in beat.Notes)
                            {
                                if (note.IsTieDestination || note.IsDead)
                                    continue;
                                notes.Add(new BarNote(index, (int)bar.Index, (long)Math.Round(beat.PlaybackStart), TiedLength(note), (int)note.RealValue,
                                    Velocity((int)note.Dynamics)));
                                count++;
                            }
                        }
            if (count == 0)
                continue;
            var info = track.PlaybackInfo;
            tracks.Add(new ArrangementTrack(index, string.IsNullOrWhiteSpace(track.Name) ? $"Track {track.Index + 1}" : FileImport.Clean(track.Name),
                (int)info.Program, (int)info.PrimaryChannel, count));
            setup.Add(((int)info.PrimaryChannel, (int)info.Program, (int)Math.Min(127, info.Volume * 8), (int)Math.Min(127, info.Balance * 8)));
        }
        return new Arrangement(tracks, notes, setup, score.MasterBars.Count);
    }

    // A tied note sounds over the beats it is tied to (in the order written; good enough for a backing part).
    private static long TiedLength(AlphaTab.Model.Note note)
    {
        var length = (long)Math.Round(note.Beat.PlaybackDuration);
        for (var tied = note.TieDestination; tied is not null && tied != note; tied = tied.TieDestination)
            length += (long)Math.Round(tied.Beat.PlaybackDuration);
        return Math.Max(1, length);
    }

    // alphaTab's dynamics PPP (0) … FFF (7) on MIDI velocities.
    private static int Velocity(int dynamic) => Math.Clamp(15 + 16 * dynamic, 1, 127);

    private static Arrangement FromMidi(byte[] data)
    {
        var midi = MidiFileReader.Read(data);
        double scale = (double)Ticks.PerQuarter / midi.TicksPerQuarter;
        var bars = MidiImport.Bars(midi); // the same bars as the drum part of the import
        var tracks = new List<ArrangementTrack>();
        var notes = new List<BarNote>();
        var setup = new List<(int, int, int, int)>();
        foreach (var (track, number) in midi.Tracks.Select((t, i) => (t, i)))
            foreach (var channel in track.Notes.Select(n => n.Channel).Distinct().Where(c => c != DrumChannel).Order())
            {
                var index = tracks.Count;
                var own = track.Notes.Where(n => n.Channel == channel).ToList();
                foreach (var n in own)
                {
                    var bar = MidiImport.BarAt(bars, n.Tick);
                    notes.Add(new BarNote(index, bar, (long)Math.Round((n.Tick - bars[bar].Start) * scale), (long)Math.Max(1, Math.Round(n.Length * scale)), n.Key, n.Velocity));
                }
                var program = track.Programs.GetValueOrDefault(channel);
                var name = track.Name is { Length: > 0 } named ? named : $"Track {number + 1}";
                tracks.Add(new ArrangementTrack(index, track.Notes.Select(n => n.Channel).Distinct().Count(c => c != DrumChannel) > 1 ? $"{name} ({channel + 1})" : name,
                    program, channel, own.Count));
                setup.Add((channel, program, 100, 64));
            }
        return new Arrangement(tracks, notes, setup, bars.Count);
    }

    private const int DrumChannel = 9;

    /// <summary>
    /// The instruments that play as one MIDI file on the transport's ticks: each written bar's notes at every place the bar is
    /// played (<paramref name="timeline"/>), the tempo of <paramref name="tempoMap"/>. A note longer than its played bar is cut at
    /// the next played bar when that is not the written one after it (a jump), so nothing hangs over.
    /// </summary>
    /// <param name="playing">The tracks that sound (mute and solo, #62); null = all.</param>
    /// <param name="volume">An instrument's volume 0–1 by track (mixer, #66), scaling its own channel volume; null = as written.</param>
    /// <param name="firstBar">The file's bar of the song's first bar (<see cref="FirstBarOf"/>).</param>
    public MidiFile ToMidi(Timeline timeline, TempoMap tempoMap, IReadOnlySet<int>? playing = null, int firstBar = 0, Func<int, double>? volume = null)
    {
        var midi = new MidiFile { Division = Ticks.PerQuarter };
        var handler = new AlphaSynthMidiFileHandler(midi, true);
        foreach (var change in tempoMap.Changes)
            handler.AddTempo(change.Tick, change.Bpm);
        foreach (var (track, (channel, program, level, pan)) in Tracks.Zip(_setup))
        {
            if (playing is not null && !playing.Contains(track.Index))
                continue;
            handler.AddProgramChange(0, 0, channel, program);
            handler.AddControlChange(0, 0, channel, ControllerType.VolumeCoarse, (byte)Math.Round(level * Math.Clamp(volume?.Invoke(track.Index) ?? 1, 0, 1)));
            handler.AddControlChange(0, 0, channel, ControllerType.PanCoarse, pan);
        }
        foreach (var e in Events(timeline, playing, firstBar))
            handler.AddNote(0, e.Tick, e.Length, e.Key, e.Velocity, e.Channel);
        handler.FinishTrack(0, timeline.TotalTicks);
        return midi;
    }

    /// <summary>The notes that sound, on the transport's ticks, in time order (what <see cref="ToMidi"/> writes).</summary>
    public IReadOnlyList<ArrangementNote> Events(Timeline timeline, IReadOnlySet<int>? playing = null, int firstBar = 0)
    {
        var byBar = _notes.Where(n => n.Bar >= 0 && (playing is null || playing.Contains(n.Track))).ToLookup(n => n.Bar);
        var measures = timeline.Measures;
        var events = new List<ArrangementNote>();
        for (var i = 0; i < measures.Count; i++)
        {
            var bar = measures[i];
            var end = i + 1 < measures.Count ? measures[i + 1].StartTick : timeline.TotalTicks;
            var continues = i + 1 < measures.Count && measures[i + 1].WrittenIndex == bar.WrittenIndex + 1;
            foreach (var n in byBar[bar.WrittenIndex + firstBar])
            {
                var start = bar.StartTick + n.Tick;
                if (start >= end)
                    continue;
                var length = continues ? n.Length : Math.Min(n.Length, end - start);
                events.Add(new ArrangementNote(start, length, n.Key, n.Velocity, Tracks[n.Track].Channel, n.Track));
            }
        }
        return [.. events.OrderBy(e => e.Tick)];
    }
}

/// <summary>A note of the band on the transport's ticks (#62).</summary>
public readonly record struct ArrangementNote(long Tick, long Length, int Key, int Velocity, int Channel, int Track);
