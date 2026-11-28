using Drumpilot.Core.Practice;

namespace Drumpilot.Core.Tests;

/// <summary>#42: the tempo trainer's two modes.</summary>
public class TempoTrainerTests
{
    [Fact]
    public void Step_goes_up_after_enough_clean_rounds_in_a_row_and_stops_at_the_target()
    {
        var trainer = new TempoTrainer(new TempoTrainerSettings(TempoTrainerMode.Step, 80, 85, StepBpm: 3, CleanLoops: 2));
        trainer.Bpm.ShouldBe(80);
        trainer.RoundDone(clean: true).ShouldBe(80);
        trainer.RoundDone(clean: false).ShouldBe(80); // the row starts again
        trainer.RoundDone(clean: true).ShouldBe(80);
        trainer.RoundDone(clean: true).ShouldBe(83);
        trainer.RoundDone(clean: true).ShouldBe(83);
        trainer.RoundDone(clean: true).ShouldBe(85); // not above the target
        trainer.GoalReached.ShouldBeFalse();
        trainer.RoundDone(clean: true);
        trainer.RoundDone(clean: true).ShouldBe(85);
        trainer.GoalReached.ShouldBeTrue();
    }

    [Fact]
    public void Step_slows_down_after_a_failed_round_but_not_below_the_start()
    {
        var trainer = new TempoTrainer(new TempoTrainerSettings(TempoTrainerMode.Step, 80, 100, StepBpm: 5, CleanLoops: 1, SlowDownBpm: 3, FailedLoops: 1));
        trainer.RoundDone(clean: true).ShouldBe(85);
        trainer.RoundDone(clean: false).ShouldBe(82);
        trainer.RoundDone(clean: false).ShouldBe(80);
        trainer.RoundDone(clean: false).ShouldBe(80);
    }

    [Fact]
    public void The_exercise_rule_steps_up_after_5_clean_and_down_after_10_failed_and_tells_the_tempo_passed()
    {
        // Owner (#56): start at 60 (or the last step), +5 after 5 clean loops in a row, −5 after 10 failed loops at one tempo.
        var trainer = new TempoTrainer(new TempoTrainerSettings(TempoTrainerMode.Step, 60, 80, MinBpm: 30));
        for (var i = 0; i < 4; i++)
            trainer.RoundDone(clean: true).ShouldBe(60);
        trainer.PassedBpm.ShouldBeNull();
        trainer.RoundDone(clean: true).ShouldBe(65);
        trainer.PassedBpm.ShouldBe(60);
        for (var i = 0; i < 9; i++)
            trainer.RoundDone(clean: i % 2 == 0).ShouldBe(65); // clean ones between do not reset the failures
        trainer.Failed.ShouldBe(4);
        for (var i = 0; i < 5; i++)
            trainer.RoundDone(clean: false);
        trainer.Bpm.ShouldBe(65);
        trainer.RoundDone(clean: false).ShouldBe(60); // the tenth failed loop at 65
        trainer.Failed.ShouldBe(0);
        for (var i = 0; i < 10; i++)
            trainer.RoundDone(clean: false);
        trainer.Bpm.ShouldBe(55); // below the start, down to the floor
    }

    [Theory]
    [InlineData(null, 80, 60)]
    [InlineData(70.0, 80, 75)] // the step above the best clean tempo
    [InlineData(78.0, 80, 80)] // not above the goal
    [InlineData(null, 50, 50)]
    public void An_exercise_starts_at_60_or_one_step_above_its_best(double? best, double goal, int start) =>
        TempoTrainer.ExerciseStart(best, goal).ShouldBe(start);

    [Fact]
    public void Burst_alternates_above_the_target_with_the_target()
    {
        var trainer = new TempoTrainer(new TempoTrainerSettings(TempoTrainerMode.Burst, 80, 90, BurstPercent: 10));
        trainer.Bpm.ShouldBe(99);
        trainer.RoundDone(clean: false).ShouldBe(90);
        trainer.RoundDone(clean: true).ShouldBe(99); // whatever the round was like
        trainer.RoundDone(clean: true).ShouldBe(90);
    }
}
