namespace Drumpilot.Core.Practice;

/// <summary>How the tempo trainer (#42) moves the tempo from loop round to loop round.</summary>
public enum TempoTrainerMode
{
    Off,

    /// <summary>+<see cref="TempoTrainerSettings.StepBpm"/> after <see cref="TempoTrainerSettings.CleanLoops"/> clean rounds in a row, up to the target.</summary>
    Step,

    /// <summary>Rounds above the target (+<see cref="TempoTrainerSettings.BurstPercent"/> %) alternate with rounds at the target.</summary>
    Burst,
}

/// <summary>
/// The tempo trainer's options (owner refinements on #42 and #56). <see cref="SlowDownBpm"/> 0 = no slow-down; it comes after
/// <see cref="FailedLoops"/> failed rounds at one tempo, never below <see cref="MinBpm"/> (0 = the start tempo).
/// </summary>
public sealed record TempoTrainerSettings(TempoTrainerMode Mode, int StartBpm, int TargetBpm, int StepBpm = 5, int CleanLoops = 5, int SlowDownBpm = 5,
    int BurstPercent = 10, int FailedLoops = 10, int MinBpm = 0)
{
    /// <summary>The faster tempo of a burst round.</summary>
    public int BurstBpm => (int)Math.Round(TargetBpm * (1 + BurstPercent / 100.0));
}

/// <summary>
/// The tempo trainer (#42): told after every complete loop round whether it was clean, it says the tempo of the next one. Step: up by
/// the step after enough clean rounds in a row, never above the target, and (optionally) down after enough failed rounds at one
/// tempo; the goal is reached with enough clean rounds at the target. The exercises' default (owner, #56): +5 after 5 clean, −5
/// after 10 failed. Burst: above the target and at it
/// in turn. A continuous ramp regardless of accuracy is not wanted (owner).
/// </summary>
public sealed class TempoTrainer(TempoTrainerSettings settings)
{
    /// <summary>Where an exercise's practice starts (owner, #56): at 60 BPM, or one step above its best clean tempo; never above the goal.</summary>
    public static int ExerciseStart(double? bestCleanBpm, double goalBpm, int stepBpm = 5) =>
        (int)Math.Round(Math.Min(goalBpm, bestCleanBpm is { } best ? best + stepBpm : ExerciseStartBpm));

    public const int ExerciseStartBpm = 60;

    public TempoTrainerSettings Settings { get; } = settings;

    /// <summary>The tempo of the round that plays now.</summary>
    public int Bpm { get; private set; } = settings.Mode == TempoTrainerMode.Burst ? settings.BurstBpm : Math.Min(settings.StartBpm, settings.TargetBpm);

    /// <summary>Clean rounds in a row at <see cref="Bpm"/> (Step).</summary>
    public int CleanInARow { get; private set; }

    /// <summary>Failed rounds at <see cref="Bpm"/> (Step); the slow-down comes after <see cref="TempoTrainerSettings.FailedLoops"/>.</summary>
    public int Failed { get; private set; }

    /// <summary>Step: the target tempo was played clean often enough.</summary>
    public bool GoalReached { get; private set; }

    /// <summary>The tempo of the last step passed (clean often enough), null before; the player's progress (#53, #56).</summary>
    public int? PassedBpm { get; private set; }

    private int Floor => Math.Min(Settings.MinBpm > 0 ? Settings.MinBpm : Settings.StartBpm, Settings.TargetBpm);

    private bool _burstRound = settings.Mode == TempoTrainerMode.Burst;

    /// <summary>The player set the tempo by hand: the trainer goes on from there, counting again.</summary>
    public void MoveTo(int bpm)
    {
        if (Settings.Mode != TempoTrainerMode.Step || bpm == Bpm)
            return;
        (Bpm, CleanInARow, Failed) = (bpm, 0, 0);
        GoalReached &= bpm >= Settings.TargetBpm;
    }

    /// <summary>A round was complete: the tempo of the next one.</summary>
    public int RoundDone(bool clean)
    {
        switch (Settings.Mode)
        {
            case TempoTrainerMode.Step when clean:
                if (++CleanInARow < Settings.CleanLoops)
                    break;
                PassedBpm = Bpm;
                if (Bpm >= Settings.TargetBpm)
                    GoalReached = true;
                else
                {
                    Bpm = Math.Min(Settings.TargetBpm, Bpm + Settings.StepBpm);
                    (CleanInARow, Failed) = (0, 0);
                }
                break;
            case TempoTrainerMode.Step:
                CleanInARow = 0;
                if (Settings.SlowDownBpm > 0 && ++Failed >= Math.Max(1, Settings.FailedLoops) && Bpm > Floor)
                    (Bpm, Failed) = (Math.Max(Floor, Bpm - Settings.SlowDownBpm), 0);
                break;
            case TempoTrainerMode.Burst:
                _burstRound = !_burstRound;
                Bpm = _burstRound ? Settings.BurstBpm : Settings.TargetBpm;
                break;
        }
        return Bpm;
    }
}
