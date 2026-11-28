using Drumpilot.Core.Music;
using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>What a practice goal measures (#61, mockup 11 "Goals").</summary>
public enum GoalKind
{
    /// <summary>Minutes practised today.</summary>
    DailyMinutes,

    /// <summary>Minutes practised this week (Monday to Sunday).</summary>
    WeeklyMinutes,

    /// <summary>A library item's best clean tempo reaches the target BPM.</summary>
    ItemTempo,

    /// <summary>The mean offset of an instrument group over the last 7 days stays within ± the target ms.</summary>
    GroupTiming,
}

/// <summary>A practice goal (#61, table <c>Goals</c>).</summary>
public sealed class PracticeGoal
{
    public int Id { get; set; }
    public int ProfileId { get; set; } = 1;
    public GoalKind Kind { get; set; }

    /// <summary>Minutes, BPM or ms, by kind.</summary>
    public double Target { get; set; }

    /// <summary><see cref="GoalKind.ItemTempo"/>: the item; deleting it removes the goal.</summary>
    public int? LibraryItemId { get; set; }

    /// <summary><see cref="GoalKind.GroupTiming"/>: the instrument group.</summary>
    public InstrumentGroup? Group { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Practice goals (#61). Each call opens its own short-lived context.</summary>
public sealed class GoalRepository(string databasePath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The goals in the order they were added.</summary>
    public IReadOnlyList<PracticeGoal> List()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.Goals.AsNoTracking().Where(g => g.ProfileId == 1).OrderBy(g => g.CreatedAt).ThenBy(g => g.Id).ToList();
    }

    public int Add(GoalKind kind, double target, int? itemId = null, InstrumentGroup? group = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var goal = new PracticeGoal
        {
            Kind = kind, Target = target, CreatedAt = _clock.GetUtcNow(),
            LibraryItemId = kind == GoalKind.ItemTempo ? itemId : null,
            Group = kind == GoalKind.GroupTiming ? group ?? InstrumentGroup.Snare : null,
        };
        db.Goals.Add(goal);
        db.SaveChanges();
        return goal.Id;
    }

    public bool Remove(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.Goals.Where(g => g.Id == id).ExecuteDelete() > 0;
    }
}
