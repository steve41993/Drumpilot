using Drumpilot.Core.Judging;
using Drumpilot.Core.Practice;

namespace Drumpilot.Core.Tests;

/// <summary>#54: which exercises of a course are done, open or locked.</summary>
public class CoursePathTests
{
    [Fact]
    public void An_A_passes_and_opens_the_next_exercise()
    {
        CoursePath.IsDone(PerformGrade.A).ShouldBeTrue();
        CoursePath.IsDone(PerformGrade.S).ShouldBeTrue();
        CoursePath.IsDone(PerformGrade.B).ShouldBeFalse();
        CoursePath.IsDone(null).ShouldBeFalse();

        CoursePath.States([(PerformGrade.S, false), (PerformGrade.A, false), (PerformGrade.B, false), (null, false)])
            .ShouldBe([StepState.Done, StepState.Done, StepState.Current, StepState.Locked]);
        CoursePath.States([(null, false), (null, false)]).ShouldBe([StepState.Current, StepState.Locked]);
        CoursePath.States([]).ShouldBeEmpty();
    }

    [Fact]
    public void An_exercise_unlocked_by_hand_is_open_and_opens_the_next_when_done()
    {
        // "Unlock anyway" on the third: the second stays where the course continues.
        CoursePath.States([(null, false), (null, false), (null, true), (null, false)])
            .ShouldBe([StepState.Current, StepState.Locked, StepState.Open, StepState.Locked]);
        CoursePath.States([(null, false), (null, false), (PerformGrade.A, true), (null, false)])
            .ShouldBe([StepState.Current, StepState.Locked, StepState.Done, StepState.Open]);
        // Done stays done, even when an exercise before it is not (it was moved up the path later).
        CoursePath.States([(null, false), (PerformGrade.A, false)]).ShouldBe([StepState.Current, StepState.Done]);
    }
}
