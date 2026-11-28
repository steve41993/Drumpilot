using AlphaTab.Midi;
using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.Audio;

/// <summary>
/// The drum part as a General MIDI file for the synthesizer (#21), built from the <see cref="Timeline"/> (not via alphaTab's
/// score generator), so repeats, jumps and tempo changes are exactly those of the transport. MIDI ticks = our ticks (960 per quarter).
/// </summary>
public static class DrumMidi
{
    public const int Channel = 9; // GM percussion

    private const double GraceSeconds = 0.03; // flam / drag grace notes before the main note
    private const long NoteLength = Ticks.PerQuarter / 4;

    /// <param name="tempoMap">The transport's map: the song's own, or scaled to the practice tempo.</param>
    public static MidiFile Build(Song song, Timeline timeline, TempoMap tempoMap, DrumKitLayout kit)
    {
        var midi = new MidiFile { Division = Ticks.PerQuarter };
        var handler = new AlphaSynthMidiFileHandler(midi, true);
        foreach (var change in tempoMap.Changes)
            handler.AddTempo(change.Tick, change.Bpm);
        foreach (var bar in timeline.Measures)
        {
            var signature = song.Measures[bar.WrittenIndex].TimeSignature;
            handler.AddTimeSignature(bar.StartTick, signature.Numerator, signature.Denominator);
        }
        handler.AddProgramChange(0, 0, Channel, 0);
        handler.AddControlChange(0, 0, Channel, ControllerType.VolumeCoarse, 127);
        foreach (var (tick, key, velocity) in Hits(timeline, tempoMap, kit).OrderBy(h => h.Tick))
            handler.AddNote(0, tick, NoteLength, key, velocity, Channel);
        handler.FinishTrack(0, timeline.TotalTicks);
        return midi;
    }

    /// <summary>Every sounding hit: the note itself plus grace notes for flams and drags and the strokes of a buzz.</summary>
    public static IEnumerable<(long Tick, int Key, int Velocity)> Hits(Timeline timeline, TempoMap tempoMap, DrumKitLayout kit) =>
        NoteHits(timeline, tempoMap, kit).Select(h => (h.Tick, h.Key, h.Velocity));

    /// <summary>The strikes with the note each comes from (a VST3 instrument maps it to the module's own note, #110).</summary>
    public static IEnumerable<(long Tick, Note Note, int Key, int Velocity)> NoteHits(Timeline timeline, TempoMap tempoMap, DrumKitLayout kit)
    {
        foreach (var timed in timeline.Notes())
        {
            var note = timed.Note;
            var key = kit.Glyphs[kit.ArticulationIndex(note)].MidiNote;
            var velocity = Velocity(note.Dynamic);
            var grace = (long)(GraceSeconds * tempoMap.TempoAt(timed.Tick) / 60 * Ticks.PerQuarter);
            if (note.Articulation.HasFlag(Articulation.Flam))
                yield return (Math.Max(0, timed.Tick - grace), note, key, 45);
            if (note.Articulation.HasFlag(Articulation.Drag))
            {
                yield return (Math.Max(0, timed.Tick - 2 * grace), note, key, 45);
                yield return (Math.Max(0, timed.Tick - grace), note, key, 45);
            }
            yield return (timed.Tick, note, key, velocity);
            if (note.Articulation.HasFlag(Articulation.Buzz))
                for (var stroke = 1; stroke < 4; stroke++)
                    yield return (timed.Tick + stroke * Ticks.PerQuarter / 16, note, key, velocity / 2);
        }
    }

    // One table for playback and the MIDI export (#80).
    public static int Velocity(Dynamic dynamic) => Drumpilot.Notation.Export.SongExport.Velocity(dynamic);
}
