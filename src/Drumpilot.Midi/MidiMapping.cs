using System.Text.Json;
using System.Text.Json.Serialization;
using Drumpilot.Core.Music;

namespace Drumpilot.Midi;

/// <summary>What a MIDI note means on the kit: instrument, zone and, for the hi-hat, an explicitly open note.</summary>
public sealed record MappedPad(DrumInstrument Instrument, Zone Zone = Zone.Default, Articulation Articulation = Articulation.None);

/// <summary>
/// One pad of a profile: the notes the module sends for it and the velocity range the player's soft and hard hits produce,
/// which is stretched to 1–127 so dynamics compare across pads (#25).
/// </summary>
/// <param name="OpenNotes">Hi-hat only: the notes the module sends for an open hi-hat (e.g. 46). The pedal decides open / closed;
/// these count as open only before the pedal has sent anything (#118).</param>
public sealed record PadMapping(MappedPad Pad, IReadOnlyList<int> Notes, int VelocityMin = 1, int VelocityMax = 127, IReadOnlyList<int>? OpenNotes = null)
{
    public bool IsOpenNote(int note) => OpenNotes?.Contains(note) == true;

    public int Normalize(int velocity)
    {
        if (VelocityMax <= VelocityMin)
            return velocity;
        var scaled = 1 + (velocity - VelocityMin) * 126.0 / (VelocityMax - VelocityMin);
        return (int)Math.Round(Math.Clamp(scaled, 1, 127));
    }

    /// <summary>Normalized velocities below this are ghost notes (step input, #84).</summary>
    public const int GhostBelow = 40;

    /// <summary>Normalized velocities from this on are accents (step input, #84).</summary>
    public const int AccentFrom = 105;

    /// <summary>The written dynamic of a hit: ghost, normal or accent, judged on the normalized velocity, so soft and hard
    /// mean the same on every pad.</summary>
    public Dynamic DynamicOf(int velocity) => Normalize(velocity) switch
    {
        < GhostBelow => Dynamic.Ghost,
        >= AccentFrom => Dynamic.Accent,
        _ => Dynamic.Normal,
    };
}

/// <summary>
/// A mapping profile (#25): MIDI notes → pads, plus the hi-hat pedal controller. Poly aftertouch on a pad's note chokes that pad.
/// <see cref="GeneralMidi"/> is the built-in default; the user's profiles are stored in the database, one per MIDI input.
/// </summary>
public sealed record MappingProfile(string Name, IReadOnlyList<PadMapping> Pads, int HiHatController = 4, int HiHatOpenBelow = 70)
{
    /// <summary>
    /// #77: the pedal value from which the hi-hat counts as closed; between <see cref="HiHatOpenBelow"/> and this it is half-open.
    /// Null (or not above the open threshold) until the pedal is calibrated for half-open: then half-open counts as open, as before.
    /// </summary>
    public int? HiHatClosedFrom { get; init; }

    /// <summary>The pedal is calibrated for three levels: hits are judged open, half-open or closed (#77).</summary>
    public bool JudgesHalfOpen => HiHatClosedFrom is { } closed && closed > HiHatOpenBelow;

    /// <summary>Where the pedal is at a controller value (0 = open … 127 = closed).</summary>
    public HiHatPedalState PedalState(int value) =>
        value < HiHatOpenBelow ? HiHatPedalState.Open
        : JudgesHalfOpen && value < HiHatClosedFrom ? HiHatPedalState.HalfOpen
        : HiHatPedalState.Closed;

    /// <summary>A pedal value that plays a half-open hi-hat: the middle of the half-open band, or half way to the open threshold.</summary>
    public int HalfOpenValue => JudgesHalfOpen ? (HiHatOpenBelow + HiHatClosedFrom!.Value) / 2 : HiHatOpenBelow / 2;

    /// <summary>The pad a note belongs to, or null (a linear search over about 30 short rows is fast enough per hit; #226: and allocates
    /// nothing, as it runs for every message of a roll).</summary>
    public PadMapping? Find(int note)
    {
        for (var i = 0; i < Pads.Count; i++)
        {
            var notes = Pads[i].Notes;
            for (var j = 0; j < notes.Count; j++)
                if (notes[j] == note)
                    return Pads[i];
        }
        return null;
    }

    public MappedPad? Map(int note) => Find(note)?.Pad;

    /// <summary>The same profile with <paramref name="pad"/>'s row replaced (or added). Notes it takes are removed from other rows.</summary>
    public MappingProfile WithPad(PadMapping pad) => this with
    {
        Pads = Pads.Where(p => p.Pad != pad.Pad).Select(p => p with { Notes = p.Notes.Except(pad.Notes).ToList() })
            .Append(pad with { OpenNotes = pad.OpenNotes?.Intersect(pad.Notes).ToList() is { Count: > 0 } open ? open : null })
            .Select(p => p.OpenNotes is null ? p : p with { OpenNotes = p.OpenNotes.Intersect(p.Notes).ToList() is { Count: > 0 } kept ? kept : null })
            .OrderBy(p => StandardOrder(p.Pad)).ToList(),
    };

    /// <summary>
    /// The rows of the mapping table (#118): the editor's voices plus the three zones the notation distinguishes (rimshot,
    /// cross-stick, ride bell), in the order of mockup 08. Each row takes any number of notes, e.g. all zones of a single-zone
    /// hi-hat, or cymbal edges counted as the bow. Open / closed hi-hat comes from the pedal.
    /// </summary>
    public static IReadOnlyList<MappedPad> StandardPads { get; } =
    [
        new(DrumInstrument.Kick),
        new(DrumInstrument.Snare),
        new(DrumInstrument.Snare, Zone.Rim),
        new(DrumInstrument.Snare, Zone.CrossStick),
        new(DrumInstrument.HiHat),
        new(DrumInstrument.HiHatPedal),
        new(DrumInstrument.Tom1),
        new(DrumInstrument.Tom2),
        new(DrumInstrument.FloorTom),
        new(DrumInstrument.Crash1),
        new(DrumInstrument.Ride),
        new(DrumInstrument.Ride, Zone.Bell),
    ];

    /// <summary>Voices beyond the editor's (#119): shown in the table when they have notes. Songs that use them without a mapped
    /// pad are judged by instrument group.</summary>
    public static IReadOnlyList<MappedPad> OptionalPads { get; } =
    [
        new(DrumInstrument.Kick2), // a second kick trigger; a double pedal on the one kick needs no row
        new(DrumInstrument.Tom3),
        new(DrumInstrument.Tom4),
        new(DrumInstrument.Crash2),
        new(DrumInstrument.China),
        new(DrumInstrument.Splash),
        new(DrumInstrument.Cowbell),
        new(DrumInstrument.Tambourine),
        new(DrumInstrument.Clap),
    ];

    /// <summary>The row an older, zone-by-zone row belongs to (#118): hi-hat zones and open notes join the hi-hat, tom rims the tom,
    /// cymbal edges the bow. Rimshot, cross-stick and ride bell stay rows of their own.</summary>
    public static MappedPad RowOf(MappedPad pad) => pad switch
    {
        { Instrument: DrumInstrument.HiHat } => new(DrumInstrument.HiHat),
        { Instrument: DrumInstrument.Snare, Zone: Zone.Rim or Zone.CrossStick } => new(pad.Instrument, pad.Zone),
        { Instrument: DrumInstrument.Snare } => new(DrumInstrument.Snare),
        { Instrument: DrumInstrument.Ride, Zone: Zone.Bell } => new(DrumInstrument.Ride, Zone.Bell),
        _ => new(pad.Instrument),
    };

    /// <summary>
    /// The profile with one row per voice (#118): older profiles with a row per zone are merged; notes of hi-hat rows marked open
    /// become the hi-hat's <see cref="PadMapping.OpenNotes"/> (used only without pedal data). Already simplified profiles are
    /// returned unchanged.
    /// </summary>
    public MappingProfile Simplified()
    {
        if (Pads.All(p => RowOf(p.Pad) == p.Pad))
            return this;
        var rows = Pads.GroupBy(p => RowOf(p.Pad)).Select(g =>
        {
            var notes = g.SelectMany(p => p.Notes).Distinct().ToList();
            var open = g.Where(p => p.Pad.Articulation.HasFlag(Articulation.Open)).SelectMany(p => p.Notes)
                .Concat(g.SelectMany(p => p.OpenNotes ?? [])).Distinct().ToList();
            return new PadMapping(g.Key, notes, g.Min(p => p.VelocityMin), g.Max(p => p.VelocityMax), open.Count > 0 ? open : null);
        });
        return this with { Pads = rows.OrderBy(p => StandardOrder(p.Pad)).ToList() };
    }

    private static int StandardOrder(MappedPad pad)
    {
        var index = ((IList<MappedPad>)[.. StandardPads, .. OptionalPads]).IndexOf(pad);
        return index < 0 ? int.MaxValue : index;
    }

    public const string GeneralMidiName = "General MIDI";

    /// <summary>General MIDI percussion keys on the editor's voices (#118), plus the hi-hat edge notes many e-drum modules send
    /// (22 closed, 26 open). The second crash, china and splash count as the crash, the low toms as the nearer tom.</summary>
    public static MappingProfile GeneralMidi { get; } = new(GeneralMidiName,
    [
        new(new(DrumInstrument.Kick), [35, 36]),
        new(new(DrumInstrument.Snare), [38]),
        new(new(DrumInstrument.Snare, Zone.Rim), [40]),
        new(new(DrumInstrument.Snare, Zone.CrossStick), [37]),
        new(new(DrumInstrument.HiHat), [42, 46, 22, 26], OpenNotes: [46, 26]),
        new(new(DrumInstrument.HiHatPedal), [44]),
        new(new(DrumInstrument.Tom1), [50, 48]),
        new(new(DrumInstrument.Tom2), [47, 45]),
        new(new(DrumInstrument.FloorTom), [43, 41]),
        new(new(DrumInstrument.Crash1), [49, 57, 55, 52]),
        new(new(DrumInstrument.Ride), [51, 59]),
        new(new(DrumInstrument.Ride, Zone.Bell), [53]),
        new(new(DrumInstrument.Cowbell), [56]),
        new(new(DrumInstrument.Tambourine), [54]),
        new(new(DrumInstrument.Clap), [39]),
    ]);
}

/// <summary>Profiles as JSON for export, import and the database (versioned like songs).</summary>
public static class MappingProfileJson
{
    /// <summary>2: one row per voice and the hi-hat's open notes (#118); version 1 files are merged on reading.</summary>
    public const int SchemaVersion = 2;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed record Document(int SchemaVersion, string Name, int HiHatController, int HiHatOpenBelow, IReadOnlyList<PadMapping> Pads,
        int? HiHatClosedFrom = null);

    public static string ToJson(MappingProfile profile) =>
        JsonSerializer.Serialize(new Document(SchemaVersion, profile.Name, profile.HiHatController, profile.HiHatOpenBelow, profile.Pads,
            profile.HiHatClosedFrom), Options);

    /// <exception cref="FormatException">Not a mapping profile, or a newer schema version.</exception>
    public static MappingProfile FromJson(string json)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, Options);
        }
        catch (JsonException e)
        {
            throw new FormatException("Not a Drumpilot mapping profile: " + e.Message, e);
        }
        if (document is null || document.Pads is null || string.IsNullOrWhiteSpace(document.Name))
            throw new FormatException("Not a Drumpilot mapping profile.");
        if (document.SchemaVersion > SchemaVersion)
            throw new FormatException($"The profile was written by a newer Drumpilot (schema {document.SchemaVersion}).");
        if (document.Pads.SelectMany(p => p.Notes).Any(n => n is < 0 or > 127))
            throw new FormatException("MIDI notes must be 0–127.");
        if (document.HiHatClosedFrom is < 0 or > 127)
            throw new FormatException("The hi-hat thresholds must be 0–127.");
        return new MappingProfile(document.Name, document.Pads, document.HiHatController, document.HiHatOpenBelow)
            { HiHatClosedFrom = document.HiHatClosedFrom }.Simplified();
    }
}
