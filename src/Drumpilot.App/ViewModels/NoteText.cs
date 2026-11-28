using Drumpilot.App.Resources;
using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.App.ViewModels;

/// <summary>Localized names and the cell symbols of the step-grid editor (symbols as in the mockup's note-type palette).</summary>
public static class NoteText
{
    public static string Instrument(DrumInstrument instrument) => instrument switch
    {
        DrumInstrument.Crash1 => Strings.InstrumentCrash1,
        DrumInstrument.Crash2 => Strings.InstrumentCrash2,
        DrumInstrument.China => Strings.InstrumentChina,
        DrumInstrument.Splash => Strings.InstrumentSplash,
        DrumInstrument.Ride => Strings.InstrumentRide,
        DrumInstrument.HiHat => Strings.InstrumentHiHat,
        DrumInstrument.HiHatPedal => Strings.InstrumentHiHatPedal,
        DrumInstrument.Snare => Strings.InstrumentSnare,
        DrumInstrument.Tom1 => Strings.InstrumentTom1,
        DrumInstrument.Tom2 => Strings.InstrumentTom2,
        DrumInstrument.Tom3 => Strings.InstrumentTom3,
        DrumInstrument.Tom4 => Strings.InstrumentTom4,
        DrumInstrument.FloorTom => Strings.InstrumentFloorTom,
        DrumInstrument.Kick => Strings.InstrumentKick,
        DrumInstrument.Kick2 => Strings.InstrumentKick2,
        DrumInstrument.Cowbell => Strings.InstrumentCowbell,
        DrumInstrument.Tambourine => Strings.InstrumentTambourine,
        DrumInstrument.Clap => Strings.InstrumentClap,
        _ => Strings.InstrumentOther,
    };

    /// <summary>
    /// Symbol shown in a set cell. The colour shows the dynamic, so accents and ghosts get their symbol only when nothing more
    /// specific applies; open hi-hat, ornaments and zones win.
    /// </summary>
    public static string CellSymbol(GridCell cell)
    {
        if (cell.Notes.Count == 0)
            return "";
        var n = cell.Notes[0];
        var a = n.Articulation;
        return a.HasFlag(Articulation.Open) ? "o"
            : a.HasFlag(Articulation.HalfOpen) ? "ø"
            : a.HasFlag(Articulation.Closed) ? "+"
            : a.HasFlag(Articulation.Flam) ? "♪"
            : a.HasFlag(Articulation.Drag) ? "♬"
            : a.HasFlag(Articulation.Buzz) ? "z"
            : a.HasFlag(Articulation.Choke) ? "✋"
            : n.Zone switch
            {
                Zone.Rim => "◎",
                Zone.CrossStick => "✕",
                Zone.Bell => "◆",
                _ => n.Dynamic switch { Dynamic.Accent => ">", Dynamic.Ghost => "( )", _ => "" },
            };
    }

    /// <summary>Short description of a cell for the selection info, e.g. "Ghost · L" or "Accent · Rimshot".</summary>
    public static string Describe(GridCell cell)
    {
        if (cell.Notes.Count == 0)
            return Strings.EditorCellEmpty;
        var n = cell.Notes[0];
        var parts = new List<string>
        {
            n.Dynamic switch { Dynamic.Accent => Strings.NoteAccent, Dynamic.Ghost => Strings.NoteGhost, _ => Strings.NoteNormal },
        };
        var a = n.Articulation;
        if (a.HasFlag(Articulation.Open)) parts.Add(Strings.NoteOpenHiHat);
        if (a.HasFlag(Articulation.HalfOpen)) parts.Add(Strings.NoteHalfOpenHiHat);
        if (a.HasFlag(Articulation.Closed)) parts.Add(Strings.NoteClosedHiHat);
        if (a.HasFlag(Articulation.Flam)) parts.Add(Strings.NoteFlam);
        if (a.HasFlag(Articulation.Drag)) parts.Add(Strings.NoteDrag);
        if (a.HasFlag(Articulation.Buzz)) parts.Add(Strings.NoteBuzz);
        if (a.HasFlag(Articulation.Choke)) parts.Add(Strings.NoteChoke);
        parts.Add(n.Zone switch
        {
            Zone.Rim => Strings.NoteRimshot,
            Zone.CrossStick => Strings.NoteCrossStick,
            Zone.Bell => Strings.NoteBell,
            Zone.Edge => Strings.NoteEdge,
            _ => "",
        });
        parts.Add(n.Sticking switch { Sticking.Right => "R", Sticking.Left => "L", _ => "" });
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }
}
