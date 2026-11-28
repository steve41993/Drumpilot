using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Drumpilot.Mcp;

/// <summary>A step of a routine (#70): an item of the library, or a new exercise as step-grid text.</summary>
public sealed record CourseStepInput(
    [property: Description("An existing library item (from library_list); leave out for a new exercise.")] int? ItemId = null,
    [property: Description("A new exercise's title.")] string? Title = null,
    [property: Description("A new exercise's goal tempo (20–400 BPM).")] double? BpmGoal = null,
    [property: Description("A new exercise's notes as step-grid text (see exercise_create).")] string? Grid = null,
    [property: Description("What a new exercise trains and what to look out for.")] string? Description = null);

/// <summary>A cleanup suggestion for the open import review (#128).</summary>
public sealed record ImportSuggestionInput(
    [property: Description("The bar (1-based, as import_review_read numbers it).")] int Bar,
    [property: Description("The note's offset in ticks from the bar's start, as import_review_read gives it.")] int Offset,
    [property: Description("The note's instrument now, e.g. 'HiHatPedal'.")] string Instrument,
    [property: Description("Why, in one short sentence the player reads.")] string Reason,
    [property: Description("How sure, 0–1; below 0.5 it is only a flag for the player to check.")] double Confidence,
    [property: Description("The instrument it should be, e.g. 'HiHat'.")] string? To = null,
    [property: Description("The articulation it should have: None, Open, Choke, …")] string? Articulation = null,
    [property: Description("True to remove the note.")] bool Remove = false);

/// <summary>
/// The practice coach (#70): the assistant itself, working with the product tools. This prompt tells it how: look at the data first,
/// find the weak spots, then build a short routine of exercises the player can practise in Drumpilot.
/// </summary>
[McpServerPromptType]
public sealed class CoachPrompt
{
    [McpServerPrompt(Name = "practice_coach"), Description("Build a practice routine from the player's own Drumpilot data: what goes wrong, and a short course of exercises against it.")]
    public static string PracticeCoach(
        [Description("What the player wants, e.g. 'my snare rushes at fast tempos, 10 minutes a day'.")] string goal = "",
        [Description("Minutes the routine should take (default 15).")] int minutes = 15) => $"""
        You are a drum teacher coaching a player who practises with Drumpilot. Their wish: {(string.IsNullOrWhiteSpace(goal) ? "(none given: find their weakest spot)" : goal)}.
        The routine should take about {minutes} minutes.

        1. Look before you advise. Call practice_weak_spots (last 30 days), practice_days and practice_history; open the items they
           practise with library_item. Base everything on these numbers and say which ones you use. With little or no data, say so
           and build a routine for the wish alone.
        2. Name the weak spots plainly: the instrument, the tempo band, early or late (a mean offset of 8 ms or more is a tendency),
           missed or wrong notes, and the items with the lowest accuracy.
        3. Plan 3–5 exercises against them. Prefer what the player already has (library_list, courses_list); write new ones only where
           nothing fits. Keep them short (1–2 bars, looped by Drumpilot), each with one focus, and give each a goal tempo a little
           above what the data shows the player plays cleanly; practice starts at 60 BPM and climbs by itself.
        4. Each new exercise gets a description: what it trains and what to look out for, in a sentence or two.
        5. Show the plan and ask the player before you change anything. When they agree, add it with course_create (it lands in
           "My courses" on the Courses page); use exercise_create only for a single exercise.
        6. Tell them how to practise it: Practice mode with the tempo trainer, then Perform at the goal tempo; an A in Perform passes an
           exercise and opens the next.

        Never invent results the tools did not give you. The player's data stays on their computer.
        """;

    [McpServerPrompt(Name = "import_cleanup"), Description("Check the song open in Drumpilot's import review for tab artifacts and suggest cleanups the player accepts or rejects (#128).")]
    public static string ImportCleanup() => """
        Drumpilot has a song open in its import review. Tabs are often written by guitarists, so the drum track can hold notes that are
        physically awkward or simply wrong on a drum kit. Help the player clean it up before they add it.

        1. Read it with import_review_read, 32 bars at a time, until you have seen every bar from the start bar on.
        2. Look for patterns over many bars, not single notes:
           - HiHatPedal on the subdivisions between hand hi-hats, bar after bar: it is meant as hand hi-hats (to HiHat, closed).
           - Three or more crash-family cymbals (Crash1, Crash2, China, Splash) at the same offset: keep the main one, remove the others.
           - An open hi-hat (articulation Open) in a run of closed ones where it makes no musical sense: likely closed (articulation None).
           - Crash + ride together can be intended: flag it only (confidence below 0.5).
        3. Send them with import_suggest: bar, offset and instrument exactly as import_review_read gave them, the change, a short reason the
           player understands, and an honest confidence (0.8 and up when the pattern is clear and consistent). Send a whole pattern at once.
        4. Tell the player what you found in a few lines; they accept or reject each suggestion in the review (or all at once). Nothing
           changes until they do.
        """;
}
