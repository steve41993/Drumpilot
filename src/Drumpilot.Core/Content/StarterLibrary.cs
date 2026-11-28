using Drumpilot.Core.Music;
using static Drumpilot.Core.Content.DrumGrid;
using static Drumpilot.Core.Music.DrumInstrument;

namespace Drumpilot.Core.Content;

/// <summary>A bundled exercise: the technique (its description says what to look out for) and the tempo it aims at.</summary>
public sealed record StarterExercise(Song Song, double BpmGoal);

/// <summary>A bundled course: what it is about and its exercises in the order they unlock.</summary>
public sealed record StarterCourse(string Name, string Description, IReadOnlyList<StarterExercise> Exercises);

/// <summary>
/// The starter library shipped with Drumpilot (#56, courses agreed with the owner): timing drills, rudiments, rock grooves and
/// other styles, all written for Drumpilot (own work, freely distributable; docs/starter-library.md). Exercises are written at their
/// BPM goal; practice starts at 60 BPM (#56). Every course and exercise says what it trains and what to look out for.
/// </summary>
public static class StarterLibrary
{
    /// <summary>
    /// Raised when the content changes: profiles with an older version get the new courses, and their bundled exercises the new notes
    /// and descriptions (progress stays). 2: descriptions, the second kick in the double bass exercises. 3: written at the goal tempo.
    /// 4: the courses form the built-in book (#143). 5: the app's new name in the book and its exercises (#218).
    /// </summary>
    public const int Version = 5;

    public const string Tag = "Starter";

    /// <summary>The key of the built-in book (#143); its exercises in profiles from before books carry it too.</summary>
    public const string BookKey = "drumpilot.starter";

    /// <summary>The starter courses as the built-in book (#143): read-only, updated with the app, never removed.</summary>
    // A getter, not an initializer: Courses is initialised after this line.
    public static CourseBook Book => new(BookKey, "Drumpilot Starter Book", Version, Courses)
    {
        Description = "Timing, hand technique, grooves and styles: the courses that come with Drumpilot.",
        Author = "Drumpilot",
    };

    public static IReadOnlyList<StarterCourse> Courses { get; } =
    [
        new("Timing Foundations",
            "Your inner clock: notes of every length exactly with the click, at slow tempi too, and the backbeat that holds a band " +
            "together. Play everything on one surface (or the snare) and listen more than you look. Look out for: the notes sit on the " +
            "click, not just near it; the timing line stays around 0 ms instead of drifting early (rushing) or late (dragging); relaxed " +
            "hands, the stick bounces back by itself.",
            TimingFoundations()),
        new("Hand Technique 1",
            "The basic rudiments: rolls, paradiddles, flams and drags, the vocabulary of every fill. Play them on the snare with the " +
            "sticking written under the notes. Look out for: both hands equally loud and even (the weaker hand sets the tempo); accents " +
            "clearly louder than the other notes, which stay low; play slowly and cleanly first, speed comes from the tempo trainer.",
            HandTechnique()),
        new("Groove Basics",
            "The rock beat and its variations: hi-hat, snare and kick together, then open hi-hat, crash and the first fills. Look out " +
            "for: a steady hi-hat that never stops or wobbles when the kick or snare joins; snare on 2 and 4 strong and even; after a " +
            "fill the groove comes back exactly on 1, without speeding up during the fill.",
            GrooveBasics()),
        new("Styles",
            "Grooves beyond rock: funk with ghost notes, shuffles, jazz, bossa nova and metal double bass. Each style has its own feel, " +
            "so listen to a few songs in it first. Look out for: the dynamics that make the style (quiet ghost notes, light ride, soft " +
            "cross-stick); triplet feel in shuffle and jazz instead of straight eighths; in double bass both feet equally loud and even.",
            Styles()),
    ];

    private const string Alternate16 = "RLRL RLRL RLRL RLRL";
    private const string Backbeat = "---- x--- ---- x---";
    private const string Eighths = "x-x- x-x- x-x- x-x-";

    // Goal tempi 60–100 BPM: subdivisions on one surface, slow control, the backbeat (also with the gap click, #44).
    private static List<StarterExercise> TimingFoundations() =>
    [
        Exercise("Quarter notes", 80, ["Timing"],
            "One note on every click, alternating hands. Look out for: the stroke lands exactly with the click, so you hear one sound, not two.",
            Bar(16, "R--- L--- R--- L---", (Snare, "x--- x--- x--- x---"))),
        Exercise("Eighth notes", 90, ["Timing"],
            "Two even notes per click. Look out for: the \"and\" is exactly halfway between the clicks; both hands sound the same.",
            Bar(16, "R-L- R-L- R-L- R-L-", (Snare, Eighths))),
        Exercise("Eighth-note triplets", 80, ["Timing"],
            "Three even notes per click, count \"1-trip-let\". The lead hand changes on every beat. Look out for: three equal notes, " +
            "not two short ones and a long one (that would be a shuffle).",
            Bar(12, "RLR LRL RLR LRL", (Snare, "xxx xxx xxx xxx"))),
        Exercise("Sixteenth notes", 80, ["Timing"],
            "Four even notes per click, count \"1-e-and-a\". Look out for: no hand faster than the other; keep the strokes low and relaxed.",
            Bar(16, Alternate16, (Snare, "xxxx xxxx xxxx xxxx"))),
        Exercise("Subdivision ladder", 80, ["Timing"],
            "One bar each of quarters, eighths, triplets and sixteenths. Look out for: the click never moves; only the number of notes " +
            "between the clicks changes, especially from eighths to triplets and back.",
            [new Section("Quarters", 0, 0), new Section("Eighths", 1, 1), new Section("Triplets", 2, 2), new Section("Sixteenths", 3, 3)],
            Bar(16, "R--- L--- R--- L---", (Snare, "x--- x--- x--- x---")),
            Bar(16, "R-L- R-L- R-L- R-L-", (Snare, Eighths)),
            Bar(12, "RLR LRL RLR LRL", (Snare, "xxx xxx xxx xxx")),
            Bar(16, Alternate16, (Snare, "xxxx xxxx xxxx xxxx"))),
        Exercise("Slow backbeat", 60, ["Timing"],
            "Kick on 1 and 3, snare on 2 and 4, very slowly. Slow is harder than it seems: the gaps are long. Look out for: no rushing " +
            "into the next note; count the eighths in your head.",
            Bar(16, null, (Kick, "x--- ---- x--- ----"), (Snare, Backbeat))),
        Exercise("Backbeat on 2 and 4", 100, ["Timing", "Gap click"],
            "The backbeat with the hi-hat foot on every beat. Then switch on the gap click (G) and keep the time through the silent " +
            "bars. Look out for: the silent bars land on the click again; the summary compares your timing with and without it.",
            Bar(16, null, (HiHatPedal, "x--- x--- x--- x---"), (Kick, "x--- ---- x--- ----"), (Snare, Backbeat))),
        Exercise("Offbeat eighths", 100, ["Timing"],
            "Hi-hat only on the \"and\"s, between the clicks. Look out for: the hi-hat must not slide towards the click; count \"1 and\" " +
            "out loud at first.",
            Bar(16, null, (HiHat, "--x- --x- --x- --x-"), (Kick, "x--- ---- x--- ----"), (Snare, Backbeat))),
    ];

    // Goal tempi 90–120 BPM (the rolls count in 32nds and 16th triplets).
    private static List<StarterExercise> HandTechnique() =>
    [
        Exercise("Single stroke roll", 120, ["Rudiment"],
            "R L R L in sixteenths, an accent on every beat. Look out for: both hands at the same height and volume; the accent comes " +
            "from a higher stroke, not from pressing.",
            Bar(16, Alternate16, (Snare, "Xxxx Xxxx Xxxx Xxxx"))),
        Exercise("Double stroke roll", 110, ["Rudiment"],
            "R R L L: two strokes per hand. Look out for: the second stroke of each hand as loud as the first (let the stick bounce, " +
            "then guide it with the fingers); the four notes even, not in pairs.",
            Bar(16, "RRLL RRLL RRLL RRLL", (Snare, "xxxx xxxx xxxx xxxx"))),
        Exercise("Single paradiddle", 110, ["Rudiment"],
            "R L R R  L R L L, accent on the first note of each group. Look out for: the lead hand changes every group; the double " +
            "stroke at the end is even and does not rush.",
            Bar(16, "RLRR LRLL RLRR LRLL", (Snare, "Xxxx Xxxx Xxxx Xxxx"))),
        Exercise("Double paradiddle", 100, ["Rudiment"],
            "R L R L R R  L R L R L L in triplets: six notes per group, accent on the first. Look out for: the accent falls on every " +
            "other beat; keep the triplets even.",
            Bar(12, "RLRLRR LRLRLL", (Snare, "Xxxxxx Xxxxxx"))),
        Exercise("Paradiddle-diddle", 100, ["Rudiment"],
            "R L R R L L in triplets, accent on the first. Look out for: the two doubles in a row are even; the lead hand stays the same.",
            Bar(12, "RLRRLL RLRRLL", (Snare, "Xxxxxx Xxxxxx"))),
        Exercise("Flams", 90, ["Rudiment"],
            "A soft grace note just before the main note, with the other hand; alternating. Look out for: the grace note low and " +
            "quiet, the main note high; the two sound like one thick note (\"flam\"), not two (\"flat\") nor at once.",
            Bar(16, "R-L- R-L- R-L- R-L-", (Snare, "f-f- f-f- f-f- f-f-"))),
        Exercise("Flam accent", 90, ["Rudiment"],
            "A flam and two taps in triplets, alternating sides. Look out for: the hand of the grace note plays the next tap, so stay " +
            "low after the flam; the taps quieter than the flam.",
            Bar(12, "RLR LRL RLR LRL", (Snare, "Fxx Fxx Fxx Fxx"))),
        Exercise("Drags", 90, ["Rudiment"],
            "Two quick grace notes (a double stroke) before the main note. Look out for: the grace notes quiet and close to the main " +
            "note; the main note on the beat, not late.",
            Bar(16, "R--- L--- R--- L---", (Snare, "d--- d--- d--- d---"))),
        Exercise("Five-stroke roll", 90, ["Rudiment"],
            "Two doubles and an accent: R R L L R. Look out for: the doubles even and quiet, the accent on the \"and\" clearly louder; " +
            "the next roll starts with the other hand.",
            Bar(32, "RRLLR--- LLRRL--- RRLLR--- LLRRL---", (Snare, "xxxxX--- xxxxX--- xxxxX--- xxxxX---"))),
        Exercise("Seven-stroke roll", 90, ["Rudiment"],
            "Three doubles in triplets and an accent on the next beat. Look out for: the roll leads into the accent, which lands exactly " +
            "on the beat; relax in the rest before the next roll.",
            Bar(24, "RRLLRRL----- LLRRLLR-----", (Snare, "xxxxxxX----- xxxxxxX-----"))),
        Exercise("Nine-stroke roll", 90, ["Rudiment"],
            "Four doubles and an accent on the next beat. Look out for: all eight doubles even, without a gap where the hands change; " +
            "the accent on the beat.",
            Bar(32, "RRLLRRLLR------- LLRRLLRRL-------", (Snare, "xxxxxxxxX------- xxxxxxxxX-------"))),
        Exercise("Moving accents", 110, ["Rudiment", "Accents"],
            "Sixteenths with the accent on 1, then on \"e\", \"and\" and \"a\" (one bar each). Look out for: the sixteenths stay even " +
            "while the accent moves; unaccented notes low.",
            [new Section("On the beat", 0, 0), new Section("On e", 1, 1), new Section("On and", 2, 2), new Section("On a", 3, 3)],
            Bar(16, Alternate16, (Snare, "Xxxx Xxxx Xxxx Xxxx")),
            Bar(16, Alternate16, (Snare, "xXxx xXxx xXxx xXxx")),
            Bar(16, Alternate16, (Snare, "xxXx xxXx xxXx xxXx")),
            Bar(16, Alternate16, (Snare, "xxxX xxxX xxxX xxxX"))),
    ];

    // Goal tempi 80–120 BPM.
    private static List<StarterExercise> GrooveBasics() =>
    [
        Exercise("Rock beat", 100, ["Groove", "Rock"],
            "Eighth notes on the hi-hat, kick on 1 and 3, snare on 2 and 4. Look out for: the hi-hat keeps going evenly when the kick " +
            "and snare join; kick and hi-hat exactly together.",
            Rock("x--- ---- x--- ----")),
        Exercise("Rock beat, kick on 3 and", 100, ["Groove", "Rock"],
            "An extra kick on the \"and\" of 3. Look out for: the extra kick does not pull the hi-hat along; it sits exactly between " +
            "3 and 4.",
            Rock("x--- ---- x-x- ----")),
        Exercise("Kick variations", 100, ["Groove", "Rock"],
            "Two bars with the kick in different places (2-and, then 4-and). Look out for: the hands play the same in both bars; only " +
            "the foot changes.",
            Rock("x--- --x- x--- ----"), Rock("x--- ---- x--- --x-")),
        Exercise("Sixteenth hi-hat groove", 85, ["Groove", "Rock"],
            "One hand plays sixteenths on the hi-hat. Look out for: the hi-hat even and relaxed (wrist, not arm); the snare hand comes " +
            "in without disturbing it.",
            Bar(16, null, (HiHat, "xxxx xxxx xxxx xxxx"), (Kick, "x--- ---- x-x- ----"), (Snare, Backbeat))),
        Exercise("Open hi-hat on 4 and", 100, ["Groove", "Rock"],
            "Open the hi-hat on the \"and\" of 4 and close it with the foot on the next 1. Look out for: the open sound is short and " +
            "clearly open; the foot closes exactly on 1.",
            Bar(16, null, (HiHat, "x-x- x-x- x-x- x-o-"), (Kick, "x--- ---- x--- ----"), (Snare, Backbeat))),
        Exercise("Crash on one", 100, ["Groove", "Rock"],
            "A crash with the kick on the first beat of the phrase, then back to the hi-hat. Look out for: crash and kick exactly " +
            "together; the hand is back on the hi-hat for the next eighth.",
            Bar(16, null, (Crash1, "x--- ---- ---- ----"), (HiHat, "--x- x-x- x-x- x-x-"), (Kick, "x--- ---- x--- ----"), (Snare, Backbeat)),
            Rock("x--- ---- x--- ----")),
        Exercise("One-bar fill", 90, ["Groove", "Fill"],
            "A bar of groove, then sixteenths around the drums from the snare to the floor tom, kick on the beats. Look out for: the " +
            "fill does not speed up; the crash on the next 1 lands exactly on time.",
            [new Section("Groove", 0, 0), new Section("Fill", 1, 1)],
            Bar(16, null, (Crash1, "x--- ---- ---- ----"), (HiHat, "--x- x-x- x-x- x-x-"), (Kick, "x--- ---- x--- ----"), (Snare, Backbeat)),
            Bar(16, Alternate16, (Snare, "xxxx ---- ---- ----"), (Tom1, "---- xxxx ---- ----"), (Tom2, "---- ---- xxxx ----"),
                (FloorTom, "---- ---- ---- xxxx"), (Kick, "x--- x--- x--- x---"))),
        Exercise("Four-bar phrase", 100, ["Groove", "Fill"],
            "Three bars of groove and a short fill on beats 3 and 4, as in a song. Look out for: count the bars so the fill comes in " +
            "the fourth; the groove after it starts with the crash on 1.",
            [new Section("Groove", 0, 2), new Section("Fill", 3, 3)],
            Bar(16, null, (Crash1, "x--- ---- ---- ----"), (HiHat, "--x- x-x- x-x- x-x-"), (Kick, "x--- ---- x--- ----"), (Snare, Backbeat)),
            Rock("x--- ---- x-x- ----"),
            Rock("x--- ---- x--- ----"),
            Bar(16, "---- ---- RLRL RLRL", (HiHat, "x-x- x-x- ---- ----"), (Kick, "x--- ---- x--- ----"), (Snare, "---- x--- xxxx ----"),
                (FloorTom, "---- ---- ---- xxxx"))),
    ];

    // Funk, shuffles, jazz, bossa nova and metal double bass (the owner asked for all of them; the order is open).
    private static List<StarterExercise> Styles() =>
    [
        Exercise("Funk with ghost notes", 90, ["Groove", "Funk"],
            "Quiet ghost notes on the snare between a strong backbeat. Look out for: the ghost notes really quiet (the stick only a " +
            "few centimetres high), the backbeat loud; the contrast makes the groove.",
            Bar(16, null, (HiHat, Eighths), (Kick, "x--x ---- --x- ----"), (Snare, "-g-- X--g -g-- X--g"))),
        Exercise("Shuffle", 110, ["Groove", "Shuffle"],
            "Triplets without the middle note on the hi-hat: \"long-short\". Look out for: the short note is the last triplet, right " +
            "before the next beat; a relaxed bounce, not straight eighths.",
            Bar(12, null, (HiHat, "x-x x-x x-x x-x"), (Kick, "x-- --- x-- ---"), (Snare, "--- x-- --- x--"))),
        Exercise("Half-time shuffle", 80, ["Groove", "Shuffle"],
            "The shuffle with the backbeat only on 3 and ghost notes in the gaps of the hi-hat. Look out for: ghost notes very quiet; " +
            "the snare on 3 strong; the triplet feel never turns straight.",
            Bar(12, null, (HiHat, "x-x x-x x-x x-x"), (Kick, "x-- --- --x ---"), (Snare, "-g- -g- X-- -g-"))),
        Exercise("Jazz ride pattern", 120, ["Groove", "Jazz"],
            "\"Ding, ding-a-ding\" on the ride, the hi-hat foot on 2 and 4. Look out for: the \"a\" is the last triplet; the ride " +
            "light and flowing, the hi-hat foot crisp.",
            Bar(12, null, (Ride, "x-- x-x x-- x-x"), (HiHatPedal, "--- x-- --- x--"))),
        Exercise("Bossa nova", 120, ["Groove", "Latin"],
            "A two-bar clave on the cross-stick, the bossa kick (\"1 . . a\") and eighths on the hi-hat. Look out for: the cross-stick " +
            "pattern changes between the two bars; everything soft and even.",
            Bar(16, null, (HiHat, Eighths), (Kick, "x--x x--x x--x x--x"), (Snare, "c--- --c- ---- c---")),
            Bar(16, null, (HiHat, Eighths), (Kick, "x--x x--x x--x x--x"), (Snare, "---- c--- --c- ----"))),
        Exercise("Double bass sixteenths", 120, ["Groove", "Metal", "Double bass"],
            "Sixteenths on the kicks, alternating right and left foot (the left foot's kick is written one step lower), crash on the " +
            "beats, snare on 2 and 4. Look out for: both feet equally loud; the feet stay even when the snare comes in.",
            Bar(16, null, (Crash1, "x--- x--- x--- x---"), (Kick, "x-x- x-x- x-x- x-x-"), (Kick2, "-x-x -x-x -x-x -x-x"), (Snare, Backbeat))),
        Exercise("Double bass gallop", 120, ["Groove", "Metal", "Double bass"],
            "The gallop: an eighth and two sixteenths on the kicks, right, right, left. Look out for: the two sixteenths close and " +
            "even, the rhythm \"da, da-da\" clear; the left foot as strong as the right.",
            Bar(16, null, (Crash1, "x--- x--- x--- x---"), (Kick, "x-x- x-x- x-x- x-x-"), (Kick2, "---x ---x ---x ---x"), (Snare, Backbeat))),
    ];

    // The basic rock beat with its own kick line: 8th hi-hat, snare on 2 and 4.
    private static Measure Rock(string kick) => Bar(16, null, (HiHat, Eighths), (Kick, kick), (Snare, Backbeat));

    private static StarterExercise Exercise(string title, double goalBpm, string[] tags, string description, params Measure[] bars) =>
        Exercise(title, goalBpm, tags, description, [], bars);

    // Written at the goal tempo, the one Perform plays at (owner, #56); practice starts by the tempo progression (60 or the last step).
    private static StarterExercise Exercise(string title, double goalBpm, string[] tags, string description, Section[] sections,
        params Measure[] bars) =>
        new(new Song
        {
            Metadata = new SongMetadata(title, "Drumpilot") { Tags = [Tag, .. tags], Description = description },
            InitialTempoBpm = goalBpm,
            Measures = bars,
            Sections = sections,
        }, goalBpm);
}
