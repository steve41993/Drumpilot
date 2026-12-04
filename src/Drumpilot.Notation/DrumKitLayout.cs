using AlphaTab.Model;
using Drumpilot.Core.Music;
using CoreNote = Drumpilot.Core.Music.Note;

namespace Drumpilot.Notation;

/// <summary>Playing technique that changes how a note is drawn (beyond instrument and zone).</summary>
public enum DrumTechnique
{
    None,

    /// <summary>Open hi-hat: x notehead; the "o" above is drawn as an annotation (see <see cref="NotationAnnotation"/>).</summary>
    Open,

    /// <summary>Half-open hi-hat: circle-slash notehead.</summary>
    HalfOpen,

    /// <summary>Choked cymbal: staccato dot above (Guitar Pro convention).</summary>
    Choke,
}

/// <summary>How one instrument/zone/technique combination is drawn on the percussion staff.</summary>
/// <param name="StaffLine">Half-spaces below the top staff line (0 = top line, 8 = bottom line, negative = above).</param>
public sealed record DrumGlyph(string Name, int StaffLine, MusicFontSymbol NoteHead, int MidiNote, MusicFontSymbol Technique = MusicFontSymbol.None);

/// <summary>
/// Staff positions, noteheads and technique symbols, following Norman Weinberg's "Guide to Standardized Drumset Notation" (PAS)
/// by default. Every glyph becomes one alphaTab percussion articulation; positions can be customised per kit later.
/// </summary>
/// <remarks>
/// alphaTab draws only a fixed set of technique symbols above/below a note (edge of cymbal, staccato, up/down bow, golpe);
/// others are ignored. Weinberg's "o"/"+" for the hi-hat and the sticking letters are therefore drawn by Drumpilot itself as
/// annotations (#92); a choked cymbal uses the Guitar Pro convention (staccato dot).
/// </remarks>
public sealed class DrumKitLayout
{
    private static readonly DrumInstrument[] Cymbals =
        [DrumInstrument.Crash1, DrumInstrument.Crash2, DrumInstrument.China, DrumInstrument.Splash, DrumInstrument.Ride];

    private readonly List<DrumGlyph> _glyphs = [];
    private readonly Dictionary<(DrumInstrument, Zone, DrumTechnique), int> _index = [];

    public static DrumKitLayout Weinberg { get; } = CreateWeinberg();

    public IReadOnlyList<DrumGlyph> Glyphs => _glyphs;

    public static DrumTechnique TechniqueOf(CoreNote note) => note switch
    {
        { Instrument: DrumInstrument.HiHat } when note.Articulation.HasFlag(Articulation.HalfOpen) => DrumTechnique.HalfOpen,
        { Instrument: DrumInstrument.HiHat } when note.Articulation.HasFlag(Articulation.Open) => DrumTechnique.Open,
        _ when note.Articulation.HasFlag(Articulation.Choke) && note.Instrument.Group() is InstrumentGroup.Crashes or InstrumentGroup.Ride => DrumTechnique.Choke,
        _ => DrumTechnique.None,
    };

    /// <summary>Index of the articulation used for a note; falls back to the default zone, then to no technique.</summary>
    public int ArticulationIndex(CoreNote note)
    {
        // The closest glyph: zone and technique, then without the zone, without the technique, without both (no array: #226).
        var technique = TechniqueOf(note);
        return _index.TryGetValue((note.Instrument, note.Zone, technique), out var i)
            || _index.TryGetValue((note.Instrument, Zone.Default, technique), out i)
            || _index.TryGetValue((note.Instrument, note.Zone, DrumTechnique.None), out i)
            || _index.TryGetValue((note.Instrument, Zone.Default, DrumTechnique.None), out i)
            ? i : _index[(DrumInstrument.Other, Zone.Default, DrumTechnique.None)];
    }

    // Above: with all stems up in one voice (#94), "Outside" would put the choke dot under the lowest note of the chord (the kick).
    internal IEnumerable<InstrumentArticulation> ToAlphaTab() => _glyphs.Select((g, i) =>
        new InstrumentArticulation(g.Name, g.StaffLine, g.MidiNote, g.NoteHead, g.NoteHead, g.NoteHead,
            g.Technique, TechniqueSymbolPlacement.Above, i));

    private void Add(DrumInstrument instrument, Zone zone, int staffLine, MusicFontSymbol head, int midi,
        DrumTechnique technique = DrumTechnique.None, MusicFontSymbol symbol = MusicFontSymbol.None)
    {
        _index[(instrument, zone, technique)] = _glyphs.Count;
        var name = $"{instrument} {zone}" + (technique == DrumTechnique.None ? "" : $" {technique}");
        _glyphs.Add(new DrumGlyph(name, staffLine, head, midi, symbol));
    }

    private static DrumKitLayout CreateWeinberg()
    {
        var k = new DrumKitLayout();
        // Cymbals above the staff.
        k.Add(DrumInstrument.Crash1, Zone.Default, -2, MusicFontSymbol.NoteheadXBlack, 49);
        k.Add(DrumInstrument.Crash2, Zone.Default, -3, MusicFontSymbol.NoteheadXBlack, 57);
        k.Add(DrumInstrument.China, Zone.Default, -3, MusicFontSymbol.NoteheadXOrnate, 52);
        k.Add(DrumInstrument.Splash, Zone.Default, -2, MusicFontSymbol.NoteheadXOrnate, 55);
        k.Add(DrumInstrument.Ride, Zone.Default, 0, MusicFontSymbol.NoteheadXBlack, 51);
        k.Add(DrumInstrument.Ride, Zone.Bell, 0, MusicFontSymbol.NoteheadDiamondBlack, 53);
        k.Add(DrumInstrument.Ride, Zone.Edge, 0, MusicFontSymbol.NoteheadXOrnate, 59);
        // A choked cymbal keeps its notehead and gets a staccato dot above.
        foreach (var cymbal in Cymbals)
        {
            var plain = k._glyphs[k._index[(cymbal, Zone.Default, DrumTechnique.None)]];
            k.Add(cymbal, Zone.Default, plain.StaffLine, plain.NoteHead, plain.MidiNote, DrumTechnique.Choke, MusicFontSymbol.ArticStaccatoAbove);
        }
        k.Add(DrumInstrument.HiHat, Zone.Default, -1, MusicFontSymbol.NoteheadXBlack, 42);
        k.Add(DrumInstrument.HiHat, Zone.Default, -1, MusicFontSymbol.NoteheadXBlack, 46, DrumTechnique.Open);
        k.Add(DrumInstrument.HiHat, Zone.Default, -1, MusicFontSymbol.NoteheadCircleSlash, 46, DrumTechnique.HalfOpen);
        // Drums on the staff.
        k.Add(DrumInstrument.Tom1, Zone.Default, 1, MusicFontSymbol.NoteheadBlack, 50);
        k.Add(DrumInstrument.Tom2, Zone.Default, 2, MusicFontSymbol.NoteheadBlack, 48);
        k.Add(DrumInstrument.Snare, Zone.Default, 3, MusicFontSymbol.NoteheadBlack, 38);
        k.Add(DrumInstrument.Snare, Zone.Rim, 3, MusicFontSymbol.NoteheadSlashedBlack1, 40);
        k.Add(DrumInstrument.Snare, Zone.CrossStick, 3, MusicFontSymbol.NoteheadCircleX, 37);
        k.Add(DrumInstrument.Tom3, Zone.Default, 4, MusicFontSymbol.NoteheadBlack, 47);
        k.Add(DrumInstrument.FloorTom, Zone.Default, 5, MusicFontSymbol.NoteheadBlack, 43);
        k.Add(DrumInstrument.Tom4, Zone.Default, 6, MusicFontSymbol.NoteheadBlack, 41);
        k.Add(DrumInstrument.Kick, Zone.Default, 7, MusicFontSymbol.NoteheadBlack, 36);
        k.Add(DrumInstrument.Kick2, Zone.Default, 8, MusicFontSymbol.NoteheadBlack, 35); // one step below the kick (owner, #56)
        k.Add(DrumInstrument.HiHatPedal, Zone.Default, 9, MusicFontSymbol.NoteheadXBlack, 44);
        // Auxiliary percussion.
        k.Add(DrumInstrument.Cowbell, Zone.Default, 1, MusicFontSymbol.NoteheadTriangleUpBlack, 56);
        k.Add(DrumInstrument.Tambourine, Zone.Default, 1, MusicFontSymbol.NoteheadXOrnate, 54);
        k.Add(DrumInstrument.Clap, Zone.Default, 2, MusicFontSymbol.NoteheadXBlack, 39);
        k.Add(DrumInstrument.Other, Zone.Default, 4, MusicFontSymbol.NoteheadPlusBlack, 75);
        return k;
    }
}
