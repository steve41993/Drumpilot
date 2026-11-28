using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Import;

/// <summary>What a drum sound of a file becomes in the Core model: a voice, its zone and articulation (e.g. open hi-hat).</summary>
public sealed record DrumSound(DrumInstrument Instrument, Zone Zone = Zone.Default, Articulation Articulation = Articulation.None);

/// <summary>
/// The General MIDI percussion key map (notes 27–87) and how Drumpilot reads it (#36). GP3–GP5 and GPX store these note numbers
/// directly; GP7 and MusicXML refer to them through their articulation tables. Sounds without a voice (congas, bongos, timbales,
/// whistles …) are left for the player to assign in the review (#38).
/// </summary>
public static class GeneralMidiDrums
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [22] = "Hi-hat edge (module)", [26] = "Hi-hat edge open (module)",
        [27] = "High Q", [28] = "Slap", [29] = "Scratch Push", [30] = "Scratch Pull", [31] = "Sticks", [32] = "Square Click",
        [33] = "Metronome Click", [34] = "Metronome Bell", [35] = "Acoustic Bass Drum", [36] = "Bass Drum", [37] = "Side Stick",
        [38] = "Acoustic Snare", [39] = "Hand Clap", [40] = "Electric Snare", [41] = "Low Floor Tom", [42] = "Closed Hi-hat",
        [43] = "High Floor Tom", [44] = "Pedal Hi-hat", [45] = "Low Tom", [46] = "Open Hi-hat", [47] = "Low-Mid Tom",
        [48] = "Hi-Mid Tom", [49] = "Crash Cymbal 1", [50] = "High Tom", [51] = "Ride Cymbal 1", [52] = "Chinese Cymbal",
        [53] = "Ride Bell", [54] = "Tambourine", [55] = "Splash Cymbal", [56] = "Cowbell", [57] = "Crash Cymbal 2",
        [58] = "Vibraslap", [59] = "Ride Cymbal 2", [60] = "Hi Bongo", [61] = "Low Bongo", [62] = "Mute Hi Conga",
        [63] = "Open Hi Conga", [64] = "Low Conga", [65] = "High Timbale", [66] = "Low Timbale", [67] = "High Agogo",
        [68] = "Low Agogo", [69] = "Cabasa", [70] = "Maracas", [71] = "Short Whistle", [72] = "Long Whistle", [73] = "Short Guiro",
        [74] = "Long Guiro", [75] = "Claves", [76] = "Hi Wood Block", [77] = "Low Wood Block", [78] = "Mute Cuica",
        [79] = "Open Cuica", [80] = "Mute Triangle", [81] = "Open Triangle", [82] = "Shaker", [83] = "Jingle Bell",
        [84] = "Belltree", [85] = "Castanets", [86] = "Mute Surdo", [87] = "Open Surdo",
    };

    // Toms by pitch: the two highest go to Tom 1 / Tom 2 (the editor's voices), further mid toms to Tom 3 / Tom 4, the floor toms
    // to the floor tom. Which GM toms a file uses varies (48/45/43 or 50/47/43 …), so they are assigned per file (TomVoices).
    private static readonly int[] RackToms = [50, 48, 47, 45];
    private static readonly int[] FloorToms = [43, 41];

    private static readonly Dictionary<int, DrumSound> Fixed = new()
    {
        [35] = new(DrumInstrument.Kick),
        [36] = new(DrumInstrument.Kick),
        [37] = new(DrumInstrument.Snare, Zone.CrossStick),
        [38] = new(DrumInstrument.Snare),
        [40] = new(DrumInstrument.Snare, Zone.Rim),
        [39] = new(DrumInstrument.Clap),
        [42] = new(DrumInstrument.HiHat),
        [22] = new(DrumInstrument.HiHat),
        [44] = new(DrumInstrument.HiHatPedal),
        [46] = new(DrumInstrument.HiHat, Articulation: Articulation.Open),
        [26] = new(DrumInstrument.HiHat, Articulation: Articulation.Open),
        [49] = new(DrumInstrument.Crash1),
        [57] = new(DrumInstrument.Crash2),
        [52] = new(DrumInstrument.China),
        [55] = new(DrumInstrument.Splash),
        [51] = new(DrumInstrument.Ride),
        [59] = new(DrumInstrument.Ride), // ride 2 / edge: counted as the bow (#118)
        [53] = new(DrumInstrument.Ride, Zone.Bell),
        [54] = new(DrumInstrument.Tambourine),
        [56] = new(DrumInstrument.Cowbell),
    };

    // Guitar Pro's own percussion ids beyond General MIDI (GPX and GP3–GP5 files store them like GM keys; alphaTab's
    // PercussionMapper lists them): rimshot, half-open hi-hat, ride edge and the cymbal chokes.
    private static readonly Dictionary<int, DrumSound> GuitarPro = new()
    {
        [29] = new(DrumInstrument.Ride, Articulation: Articulation.Choke),
        [91] = new(DrumInstrument.Snare, Zone.Rim),
        [92] = new(DrumInstrument.HiHat, Articulation: Articulation.HalfOpen),
        [93] = new(DrumInstrument.Ride),
        [94] = new(DrumInstrument.Ride, Articulation: Articulation.Choke),
        [95] = new(DrumInstrument.Splash, Articulation: Articulation.Choke),
        [96] = new(DrumInstrument.China, Articulation: Articulation.Choke),
        [97] = new(DrumInstrument.Crash1, Articulation: Articulation.Choke),
        [98] = new(DrumInstrument.Crash2, Articulation: Articulation.Choke),
        [99] = new(DrumInstrument.Cowbell), [100] = new(DrumInstrument.Cowbell), [101] = new(DrumInstrument.Cowbell),
        [102] = new(DrumInstrument.Cowbell), [103] = new(DrumInstrument.Cowbell),
        [111] = new(DrumInstrument.Tambourine), [112] = new(DrumInstrument.Tambourine), [113] = new(DrumInstrument.Tambourine),
        [126] = new(DrumInstrument.Ride), [127] = new(DrumInstrument.Ride),
    };

    /// <summary>
    /// Sounds Drumpilot has no voice for, replaced or ignored by default (owner, 2026-11-01): cabasa → open hi-hat in the main drum
    /// track (ignored in other tracks), bongos → toms (high → Tom 1, low → floor tom), sticks → cross-stick; vibraslap, metronome
    /// click / bell and notes without a sound (-1) are ignored. The review (#38) shows these and can change them.
    /// </summary>
    /// <returns>Known = a default exists; Sound = the replacement, or null to ignore the notes.</returns>
    public static (bool Known, DrumSound? Sound) Substitute(int key, bool mainTrack) => key switch
    {
        69 => (true, mainTrack ? new DrumSound(DrumInstrument.HiHat, Articulation: Articulation.Open) : null),
        60 => (true, new DrumSound(DrumInstrument.Tom1)),
        61 => (true, new DrumSound(DrumInstrument.FloorTom)),
        31 => (true, new DrumSound(DrumInstrument.Snare, Zone.CrossStick)),
        58 or 33 or 34 or -1 => (true, null),
        _ => (false, null),
    };

    /// <summary>
    /// The voice of a drum written without a MIDI number (MusicXML from notation programs): its staff line in the common drum
    /// notation (DrumKitLayout: half-spaces below the top line), e.g. 3 = snare, 7 = kick. Null for lines no drum uses.
    /// </summary>
    public static DrumSound? FromStaffLine(int line) => line switch
    {
        <= -2 => new(DrumInstrument.Crash1),
        -1 => new(DrumInstrument.HiHat),
        0 => new(DrumInstrument.Ride),
        1 => new(DrumInstrument.Tom1),
        2 => new(DrumInstrument.Tom2),
        3 => new(DrumInstrument.Snare),
        4 => new(DrumInstrument.Tom3),
        5 => new(DrumInstrument.FloorTom),
        6 => new(DrumInstrument.Tom4),
        7 or 8 => new(DrumInstrument.Kick),
        9 => new(DrumInstrument.HiHatPedal),
        _ => null,
    };

    /// <summary>A Guitar Pro percussion id beyond General MIDI (91 rimshot, 92 half-open hi-hat, 94–98 chokes …), or null.</summary>
    public static DrumSound? GuitarProSound(int id) => GuitarPro.GetValueOrDefault(id);

    /// <summary>"Low-Mid Tom", or "Note 90" for keys outside the map.</summary>
    public static string Name(int note) => Names.TryGetValue(note, out var name) ? name : $"Note {note}";

    public static bool IsTom(int note) => RackToms.Contains(note) || FloorToms.Contains(note);

    /// <summary>The voice of a GM key; toms need <see cref="TomVoices"/> (null for keys without a voice).</summary>
    public static DrumSound? Sound(int note, IReadOnlyDictionary<int, DrumSound>? toms = null) =>
        Fixed.TryGetValue(note, out var sound) ? sound : toms is not null && toms.TryGetValue(note, out var tom) ? tom : null;

    /// <summary>Tom voices for the GM toms a file uses: rack toms high to low → Tom 1, Tom 2, Tom 3, Tom 4; floor toms → floor tom.</summary>
    public static IReadOnlyDictionary<int, DrumSound> TomVoices(IEnumerable<int> usedNotes)
    {
        var used = usedNotes.ToHashSet();
        DrumInstrument[] rackVoices = [DrumInstrument.Tom1, DrumInstrument.Tom2, DrumInstrument.Tom3, DrumInstrument.Tom4];
        var result = RackToms.Where(used.Contains).Select((note, i) => (note, voice: rackVoices[i]))
            .ToDictionary(t => t.note, t => new DrumSound(t.voice));
        foreach (var floor in FloorToms)
            result[floor] = new DrumSound(DrumInstrument.FloorTom);
        return result;
    }
}
