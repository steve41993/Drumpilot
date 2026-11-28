namespace Drumpilot.Core.Music;

/// <summary>Small built-in songs for previews and tests (own work, freely distributable).</summary>
public static class SampleSongs
{
    private const long Q = Ticks.PerQuarter;
    private const long E = Q / 2;
    private const long S = Q / 4;
    private const long T = Q / 3; // triplet 8th

    /// <summary>Repeated rock groove, a 16th fill around the toms, and an ending bar with crash, triplets and open hi-hat.</summary>
    public static Song RockGrooveWithFill() => new()
    {
        Metadata = new SongMetadata("Rock Groove with Fill", "Drumpilot") { Tags = ["Rock", "Demo"] },
        InitialTempoBpm = 96,
        Measures =
        [
            Groove() with { RepeatStart = true },
            Groove() with { RepeatCount = 2 },
            new Measure
            {
                Notes =
                [
                    .. Sixteenths(0, DrumInstrument.Snare),
                    .. Sixteenths(Q, DrumInstrument.Tom1),
                    .. Sixteenths(2 * Q, DrumInstrument.Tom2),
                    .. Sixteenths(3 * Q, DrumInstrument.FloorTom),
                    new Note(0, DrumInstrument.Kick), new Note(Q, DrumInstrument.Kick),
                    new Note(2 * Q, DrumInstrument.Kick), new Note(3 * Q, DrumInstrument.Kick),
                ],
            },
            new Measure
            {
                Notes =
                [
                    new Note(0, DrumInstrument.Crash1), new Note(0, DrumInstrument.Kick),
                    new Note(Q, DrumInstrument.Snare), new Note(Q + T, DrumInstrument.Snare), new Note(Q + 2 * T, DrumInstrument.Snare),
                    new Note(2 * Q, DrumInstrument.Ride, Zone.Bell), new Note(2 * Q, DrumInstrument.Kick),
                    new Note(3 * Q, DrumInstrument.Snare, Zone.CrossStick), new Note(3 * Q + E, DrumInstrument.HiHat, Articulation: Articulation.Open),
                    new Note(3 * Q + E, DrumInstrument.HiHatPedal),
                ],
            },
        ],
        Sections = [new Section("Groove", 0, 1), new Section("Fill", 2, 3)],
    };

    /// <summary>One of every notation symbol: sticking, accents, ghosts, flam, drag, buzz, rimshot, cross-stick, open/half-open/pedal
    /// hi-hat, ride bell/edge, choked cymbals, dotted rhythms and triplets. Used to check the notation (#12).</summary>
    public static Song AllSymbols() => new()
    {
        Metadata = new SongMetadata("All Symbols", "Drumpilot") { Tags = ["Test"] },
        InitialTempoBpm = 80,
        Measures =
        [
            // Paradiddles with sticking, accents on the first note of each group, the rest as ghost notes.
            new Measure
            {
                Notes = "RLRRLRLLRLRRLRLL".Select((c, i) => new Note(i * S, DrumInstrument.Snare,
                    Dynamic: i % 4 == 0 ? Dynamic.Accent : Dynamic.Ghost, Sticking: c == 'R' ? Sticking.Right : Sticking.Left)).ToArray(),
            },
            // Flam, drag, buzz roll, rimshot and cross-stick.
            new Measure
            {
                Notes =
                [
                    new Note(0, DrumInstrument.Snare, Articulation: Articulation.Flam, Sticking: Sticking.Right),
                    new Note(Q, DrumInstrument.Snare, Articulation: Articulation.Drag, Sticking: Sticking.Left),
                    new Note(2 * Q, DrumInstrument.Snare, Articulation: Articulation.Buzz),
                    new Note(3 * Q, DrumInstrument.Snare, Zone.Rim, Dynamic.Accent),
                    new Note(3 * Q + E, DrumInstrument.Snare, Zone.CrossStick),
                    new Note(0, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Kick),
                ],
            },
            // Hi-hat: closed, open, half-open; hi-hat foot on 2 and 4; ride bell and edge.
            new Measure
            {
                Notes =
                [
                    new Note(0, DrumInstrument.HiHat), new Note(E, DrumInstrument.HiHat),
                    new Note(Q, DrumInstrument.HiHat), new Note(Q + E, DrumInstrument.HiHat, Articulation: Articulation.Open),
                    new Note(2 * Q, DrumInstrument.HiHat), new Note(2 * Q + E, DrumInstrument.HiHat, Articulation: Articulation.HalfOpen),
                    new Note(3 * Q, DrumInstrument.Ride, Zone.Bell), new Note(3 * Q + E, DrumInstrument.Ride, Zone.Edge),
                    new Note(Q, DrumInstrument.HiHatPedal), new Note(3 * Q, DrumInstrument.HiHatPedal),
                    new Note(0, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Kick),
                ],
            },
            // Choked crash, splash, china; dotted 8th + 16th; 8th-note triplet; floor tom and toms.
            new Measure
            {
                Notes =
                [
                    new Note(0, DrumInstrument.Crash1, Articulation: Articulation.Choke), new Note(0, DrumInstrument.Kick),
                    new Note(Q, DrumInstrument.Snare), new Note(Q + 3 * S, DrumInstrument.Snare),
                    new Note(2 * Q, DrumInstrument.Tom1), new Note(2 * Q + T, DrumInstrument.Tom2), new Note(2 * Q + 2 * T, DrumInstrument.FloorTom),
                    new Note(3 * Q, DrumInstrument.Splash), new Note(3 * Q + E, DrumInstrument.China), new Note(3 * Q, DrumInstrument.Kick),
                ],
            },
        ],
        Sections = [new Section("Hands", 0, 1), new Section("Cymbals", 2, 3)],
    };

    /// <summary>8th hi-hat, snare on 2 and 4, kick on 1, 3 and the "and" of 3.</summary>
    public static Measure Groove() => new()
    {
        Notes =
        [
            .. Enumerable.Range(0, 8).Select(i => new Note(i * E, DrumInstrument.HiHat)),
            new Note(Q, DrumInstrument.Snare), new Note(3 * Q, DrumInstrument.Snare),
            new Note(0, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Kick), new Note(2 * Q + E, DrumInstrument.Kick),
        ],
    };

    private static IEnumerable<Note> Sixteenths(long start, DrumInstrument instrument) =>
        Enumerable.Range(0, 4).Select(i => new Note(start + i * S, instrument));
}
