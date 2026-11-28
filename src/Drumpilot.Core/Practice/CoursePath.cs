using Drumpilot.Core.Judging;

namespace Drumpilot.Core.Practice;

/// <summary>Where an exercise stands in its course (#54, mockup 06).</summary>
public enum StepState
{
    /// <summary>Not open yet: the exercise before it is not done.</summary>
    Locked,

    /// <summary>Open, but not the next one to work on (unlocked by hand further down the path).</summary>
    Open,

    /// <summary>The first open exercise that is not done: where the course continues.</summary>
    Current,

    /// <summary>Passed: at least the required Perform grade.</summary>
    Done,
}

/// <summary>
/// The unlock rule of a course (#54): an exercise is done with at least an <see cref="PerformGrade.A"/> in Perform (owner decision
/// from #40; Perform plays at the goal tempo). The first exercise is always open; the next one opens when the one before it is done
/// or when it was unlocked by hand ("Unlock anyway").
/// </summary>
public static class CoursePath
{
    public const PerformGrade Required = PerformGrade.A;

    public static bool IsDone(PerformGrade? best) => best is { } grade && grade >= Required;

    /// <param name="steps">The exercises in order: their best Perform grade and whether they were unlocked by hand.</param>
    public static IReadOnlyList<StepState> States(IReadOnlyList<(PerformGrade? Best, bool UnlockedManually)> steps)
    {
        var states = new StepState[steps.Count];
        var current = false;
        for (var i = 0; i < steps.Count; i++)
        {
            var open = i == 0 || steps[i].UnlockedManually || states[i - 1] == StepState.Done;
            states[i] = IsDone(steps[i].Best) ? StepState.Done
                : !open ? StepState.Locked
                : current ? StepState.Open
                : StepState.Current;
            current |= states[i] == StepState.Current;
        }
        return states;
    }
}
