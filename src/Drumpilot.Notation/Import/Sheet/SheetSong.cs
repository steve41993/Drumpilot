using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Import.Sheet;

/// <summary>
/// Turns the systems read from a sheet (#73) into bars of the Core model. Onsets come from the written durations, voice by voice
/// (stems up and stems down are two voices when a bar has both). A bar's time signature is taken from its length where one is
/// written (and in the first bar), otherwise the one before goes on. Instruments follow the common drum key
/// (<see cref="DrumKitLayout.Weinberg"/>): staff position and notehead.
/// </summary>
internal static class SheetSong
{
    /// <summary>The bars, and how many of them did not add up to their time signature (a sign of a misread).</summary>
    public static (List<Measure> Measures, int Mismatched) Measures(IEnumerable<SheetSystem> systems)
    {
        var measures = new List<Measure>();
        var signature = TimeSignature.FourFour;
        var mismatched = 0;
        foreach (var bar in systems.SelectMany(s => s.Bars))
        {
            if (bar.Simile && measures.Count > 0)
            {
                measures.Add(measures[^1] with { RepeatStart = bar.RepeatStart, RepeatCount = bar.RepeatEnd ? 2 : 0, Volta = null, Marker = Marker.None, Jump = Jump.None });
                continue;
            }
            var voices = bar.Events.Any(e => !e.Rest && e.Up) && bar.Events.Any(e => !e.Rest && !e.Up)
                ? bar.Events.GroupBy(e => e.Up).Select(g => g.ToList()).ToList()
                : [bar.Events];
            var notes = new List<Note>();
            long length = 0;
            foreach (var voice in voices)
            {
                long onset = 0;
                foreach (var e in voice.OrderBy(e => e.X))
                {
                    if (!e.Rest)
                        notes.AddRange(NotesOf(e, onset));
                    onset += e.Value == 0 ? signature.TicksPerMeasure : e.Duration;
                }
                length = Math.Max(length, onset);
            }
            if ((bar.Signature || measures.Count == 0) && Infer(length) is { } written)
                signature = written;
            else if (length != signature.TicksPerMeasure && length > 0)
                mismatched++;
            measures.Add(new Measure
            {
                TimeSignature = signature,
                Notes = notes.Where(n => n.Offset < signature.TicksPerMeasure).DistinctBy(n => (n.Offset, n.Instrument)).ToList(),
                RepeatStart = bar.RepeatStart,
                RepeatCount = bar.RepeatEnd ? 2 : 0,
            });
        }
        return (measures, mismatched);
    }

    /// <summary>The time signature of a bar of this length: quarters if it is whole quarters, else eighths (null for an empty bar).</summary>
    public static TimeSignature? Infer(long length)
    {
        if (length <= 0)
            return null;
        const long Quarter = Ticks.PerQuarter, Eighth = Quarter / 2;
        if (length % Quarter == 0 && length / Quarter <= 16)
            return new TimeSignature((int)(length / Quarter), 4);
        var eighths = (int)Math.Clamp(Math.Round(length / (double)Eighth), 1, 32);
        return new TimeSignature(eighths, 8);
    }

    private static IEnumerable<Note> NotesOf(SheetEvent e, long onset)
    {
        var sounds = e.Heads.Select(h => (Head: h, Sound: Sound(h, e.Open))).Where(x => x.Sound is not null).ToList();
        // An accent marks the hands' notes of a chord; the feet's only if the chord has nothing else.
        var hands = sounds.Any(x => !IsFoot(x.Sound!.Instrument));
        foreach (var (head, sound) in sounds)
        {
            var dynamic = head.Ghost ? Dynamic.Ghost
                : e.Accent && (!hands || !IsFoot(sound!.Instrument)) ? Dynamic.Accent
                : Dynamic.Normal;
            yield return new Note(onset, sound!.Instrument, sound.Zone, dynamic, sound.Articulation);
        }
    }

    private static bool IsFoot(DrumInstrument instrument) => instrument is DrumInstrument.Kick or DrumInstrument.Kick2 or DrumInstrument.HiHatPedal;

    /// <summary>The voice of a notehead: its staff position and shape in the common drum key (open = an "o" above the chord).</summary>
    internal static DrumSound? Sound(SheetHead head, bool open)
    {
        var line = head.StaffLine;
        var sound = head.Kind switch
        {
            HeadKind.Cross => line switch
            {
                <= -3 => new DrumSound(DrumInstrument.Crash2),
                -2 => new DrumSound(DrumInstrument.Crash1),
                -1 => new DrumSound(DrumInstrument.HiHat),
                0 or 1 => new DrumSound(DrumInstrument.Ride),
                2 => new DrumSound(DrumInstrument.Clap),
                3 => new DrumSound(DrumInstrument.Snare, Zone.CrossStick),
                >= 7 => new DrumSound(DrumInstrument.HiHatPedal),
                _ => new DrumSound(DrumInstrument.HiHat),
            },
            HeadKind.CircleCross => line switch
            {
                <= -1 => new DrumSound(DrumInstrument.HiHat, Articulation: Articulation.Open),
                _ => new DrumSound(DrumInstrument.Snare, Zone.CrossStick),
            },
            HeadKind.Open when line == -1 => new DrumSound(DrumInstrument.HiHat, Articulation: Articulation.HalfOpen),
            HeadKind.Diamond when line is 0 or 1 => new DrumSound(DrumInstrument.Ride, Zone.Bell),
            _ => line switch
            {
                8 => new DrumSound(DrumInstrument.Kick2),
                >= 9 => new DrumSound(DrumInstrument.Kick),
                _ => GeneralMidiDrums.FromStaffLine(line),
            },
        };
        return open && sound?.Instrument == DrumInstrument.HiHat ? sound with { Articulation = Articulation.Open } : sound;
    }
}
