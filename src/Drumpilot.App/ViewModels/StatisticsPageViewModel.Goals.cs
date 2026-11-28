using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>A goal of the goals card (mockup 11): what, how far ("18 / 30 today"), the bar, and what kind of goal.</summary>
public sealed record GoalRow(int Id, string Title, string ProgressText, double Share, bool Reached, string Detail);

/// <summary>A day of the practice calendar: 0 (none) to 4 (the daily goal or more).</summary>
public sealed record CalendarDay(DateOnly Day, int Level, string Tip)
{
    public bool L1 => Level == 1;
    public bool L2 => Level == 2;
    public bool L3 => Level == 3;
    public bool L4 => Level == 4;
}

/// <summary>A choice of the "Add goal" form.</summary>
public sealed record GoalKindChoice(GoalKind Kind, string Label);

public sealed record GroupChoice(InstrumentGroup Group, string Label);

public sealed partial class StatisticsPageViewModel
{
    /// <summary>The days of the practice calendar.</summary>
    public const int CalendarDays = 30;

    /// <summary>The minutes that fill a calendar day without a daily goal.</summary>
    public const double DefaultDailyMinutes = 30;

    private static readonly CompositeFormat StreakFormat = CompositeFormat.Parse(Strings.StatsStreakDays);
    private static readonly CompositeFormat StreakBestFormat = CompositeFormat.Parse(Strings.StatsStreakBest);
    private static readonly CompositeFormat StreakDayFormat = CompositeFormat.Parse(Strings.StatsStreakDay);
    private static readonly CompositeFormat StreakBestDayFormat = CompositeFormat.Parse(Strings.StatsStreakBestDay);
    private static readonly CompositeFormat DailyTitleFormat = CompositeFormat.Parse(Strings.GoalDailyTitle);
    private static readonly CompositeFormat WeeklyTitleFormat = CompositeFormat.Parse(Strings.GoalWeeklyTitle);
    private static readonly CompositeFormat TodayProgressFormat = CompositeFormat.Parse(Strings.GoalTodayProgress);
    private static readonly CompositeFormat WeekProgressFormat = CompositeFormat.Parse(Strings.GoalWeekProgress);
    private static readonly CompositeFormat ItemTitleFormat = CompositeFormat.Parse(Strings.GoalItemTitle);
    private static readonly CompositeFormat ItemOriginalFormat = CompositeFormat.Parse(Strings.GoalItemOriginal);
    private static readonly CompositeFormat ItemProgressFormat = CompositeFormat.Parse(Strings.GoalItemProgress);
    private static readonly CompositeFormat TimingTitleFormat = CompositeFormat.Parse(Strings.GoalTimingTitle);
    private static readonly CompositeFormat CalendarTipFormat = CompositeFormat.Parse(Strings.StatsCalendarTip);
    private static readonly CompositeFormat MilestoneTempoFormat = CompositeFormat.Parse(Strings.StatsMilestoneTempo);
    private static readonly CompositeFormat MilestoneOriginalFormat = CompositeFormat.Parse(Strings.StatsMilestoneOriginal);

    private IReadOnlyList<PracticeGoal> _goals = [];
    private Dictionary<InstrumentGroup, (double MeanMs, int Hits)?> _groupOffsets = [];

    [ObservableProperty] private string _streakText = "—";
    [ObservableProperty] private string _streakBest = "";
    [ObservableProperty] private bool _hasStreak;

    public ObservableCollection<GoalRow> Goals { get; } = [];

    [ObservableProperty] private bool _hasGoals;

    [ObservableProperty] private IReadOnlyList<CalendarDay> _calendar = [];

    /// <summary>"Midnight Drive mastered at original tempo · Nov 3": items whose goal tempo was reached, latest first.</summary>
    [ObservableProperty] private IReadOnlyList<string> _milestones = [];

    [ObservableProperty] private bool _hasMilestones;

    // "Add goal"
    public IReadOnlyList<GoalKindChoice> GoalKinds { get; } =
    [
        new(GoalKind.DailyMinutes, Strings.GoalKindDaily), new(GoalKind.WeeklyMinutes, Strings.GoalKindWeekly),
        new(GoalKind.ItemTempo, Strings.GoalKindItem), new(GoalKind.GroupTiming, Strings.GoalKindTiming),
    ];

    public IReadOnlyList<GroupChoice> Groups { get; } = Enum.GetValues<InstrumentGroup>().Where(g => g != InstrumentGroup.Other)
        .Select(g => new GroupChoice(g, RunSummaryViewModel.GroupName(g))).ToList();

    /// <summary>Items with a goal tempo to choose for an item goal.</summary>
    public ObservableCollection<StatsItemChoice> GoalItems { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewGoalNeedsItem), nameof(NewGoalNeedsGroup), nameof(NewGoalUnit))]
    [NotifyCanExecuteChangedFor(nameof(AddGoalCommand))]
    private GoalKindChoice? _newGoalKind;

    partial void OnNewGoalKindChanged(GoalKindChoice? value) => NewGoalTarget = value?.Kind switch
    {
        GoalKind.DailyMinutes => 30,
        GoalKind.WeeklyMinutes => 150,
        GoalKind.GroupTiming => 5,
        GoalKind.ItemTempo => (decimal?)(_entries.FirstOrDefault(e => e.Id == NewGoalItem?.ItemId)?.GoalTempo) ?? 100,
        _ => NewGoalTarget,
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddGoalCommand))]
    private StatsItemChoice? _newGoalItem;

    partial void OnNewGoalItemChanged(StatsItemChoice? value)
    {
        if (NewGoalKind?.Kind == GoalKind.ItemTempo && _entries.FirstOrDefault(e => e.Id == value?.ItemId)?.GoalTempo is { } goal)
            NewGoalTarget = (decimal)goal;
    }

    [ObservableProperty] private GroupChoice? _newGoalGroup;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddGoalCommand))]
    private decimal? _newGoalTarget = 30;

    public bool NewGoalNeedsItem => NewGoalKind?.Kind == GoalKind.ItemTempo;
    public bool NewGoalNeedsGroup => NewGoalKind?.Kind == GoalKind.GroupTiming;

    public string NewGoalUnit => NewGoalKind?.Kind switch
    {
        GoalKind.ItemTempo => "BPM",
        GoalKind.GroupTiming => "± ms",
        _ => "min",
    };

    [RelayCommand(CanExecute = nameof(CanAddGoal))]
    private async Task AddGoal()
    {
        if (NewGoalKind is not { } kind || NewGoalTarget is not { } target)
            return;
        await _library.AddGoalAsync(kind.Kind, (double)target, NewGoalItem?.ItemId, NewGoalGroup?.Group);
    }

    private bool CanAddGoal() => NewGoalKind is { } kind && NewGoalTarget is > 0 && (kind.Kind != GoalKind.ItemTempo || NewGoalItem is not null);

    [RelayCommand]
    private async Task RemoveGoal(GoalRow? row)
    {
        if (row is not null)
            await _library.RemoveGoalAsync(row.Id);
    }

    // The goals, the timing goals' groups measured over the last 7 days (loaded with the refresh).
    private async Task<(IReadOnlyList<PracticeGoal>, Dictionary<InstrumentGroup, (double MeanMs, int Hits)?>)> LoadGoalsAsync()
    {
        var goals = await _library.GoalsAsync();
        var since = new DateTimeOffset(DateOnly.FromDateTime(_now()).AddDays(-6).ToDateTime(TimeOnly.MinValue));
        var offsets = new Dictionary<InstrumentGroup, (double MeanMs, int Hits)?>();
        foreach (var group in goals.Where(g => g.Kind == GoalKind.GroupTiming && g.Group is not null).Select(g => g.Group!.Value).Distinct())
            offsets[group] = await _library.GroupOffsetAsync(group, since);
        return (goals, offsets);
    }

    // Streak, goals, calendar and milestones: over all items, whatever the filter.
    private void ComputeGoals()
    {
        var culture = CultureInfo.CurrentCulture;
        var today = DateOnly.FromDateTime(_now());
        var streak = Streak.Of(Runs.Select(PracticeStatistics.DayOf), today);
        HasStreak = streak.Best > 0;
        StreakText = string.Format(culture, streak.Current == 1 ? StreakDayFormat : StreakFormat, streak.Current);
        StreakBest = string.Format(culture, streak.Best == 1 ? StreakBestDayFormat : StreakBestFormat, streak.Best);

        var minutesToday = PracticeStatistics.Totals(PracticeStatistics.Between(Runs, today, today)).Seconds / 60;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var minutesWeek = PracticeStatistics.Totals(PracticeStatistics.Between(Runs, monday, today)).Seconds / 60;
        Goals.Clear();
        foreach (var goal in _goals)
        {
            var row = goal.Kind switch
            {
                GoalKind.DailyMinutes => new GoalRow(goal.Id, string.Format(culture, DailyTitleFormat, goal.Target),
                    string.Format(culture, TodayProgressFormat, Math.Floor(minutesToday), goal.Target), Math.Min(1, minutesToday / goal.Target),
                    minutesToday >= goal.Target, Strings.GoalTimeDetail),
                GoalKind.WeeklyMinutes => new GoalRow(goal.Id, string.Format(culture, WeeklyTitleFormat, goal.Target),
                    string.Format(culture, WeekProgressFormat, Math.Floor(minutesWeek), goal.Target), Math.Min(1, minutesWeek / goal.Target),
                    minutesWeek >= goal.Target, Strings.GoalTimeDetail),
                GoalKind.ItemTempo => ItemGoal(goal),
                _ => TimingGoal(goal),
            };
            if (row is not null)
                Goals.Add(row);
        }

        HasGoals = Goals.Count > 0;

        // The calendar: a day is full at the daily goal (30 min without one).
        var full = _goals.FirstOrDefault(g => g.Kind == GoalKind.DailyMinutes)?.Target ?? DefaultDailyMinutes;
        var days = PracticeStatistics.Days(Runs, today.AddDays(1 - CalendarDays), today);
        Calendar = days.Select(d => new CalendarDay(d.Day,
            d.Minutes <= 0 ? 0 : d.Minutes >= full ? 4 : d.Minutes >= full / 2 ? 3 : d.Minutes >= full / 4 ? 2 : 1,
            string.Format(culture, CalendarTipFormat, d.Day.ToString("MMM d", CultureInfo.InvariantCulture), Duration(d.Minutes * 60)))).ToList();

        // Milestones: the goal tempo reached (a song at its original tempo), when the best clean tempo first got there.
        Milestones = _entries.Where(e => e.GoalReached && e.GoalTempo is not null)
            .Select(e => (Entry: e, At: _tempos.Where(t => t.LibraryItemId == e.Id && t.Bpm >= e.GoalTempo!.Value - 1e-9).Select(t => (DateTimeOffset?)t.At).Min()))
            .OrderByDescending(m => m.At)
            .Take(5)
            .Select(m => string.Format(culture, m.Entry.Type == LibraryItemType.Song ? MilestoneOriginalFormat : MilestoneTempoFormat, m.Entry.Title, m.Entry.GoalTempo,
                m.At is { } at ? at.LocalDateTime.ToString("MMM d", CultureInfo.InvariantCulture) : "—"))
            .ToList();
        HasMilestones = Milestones.Count > 0;

        GoalItems.Clear();
        foreach (var e in _entries.Where(e => e.GoalTempo is not null).OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase))
            GoalItems.Add(new StatsItemChoice(e.Id, e.Title));
    }

    private GoalRow? ItemGoal(PracticeGoal goal)
    {
        if (_entries.FirstOrDefault(e => e.Id == goal.LibraryItemId) is not { } e)
            return null;
        var culture = CultureInfo.CurrentCulture;
        var best = e.BestCleanBpm ?? 0;
        var title = e.Type == LibraryItemType.Song && e.OriginalTempo is { } original && Math.Abs(original - goal.Target) < 0.5
            ? string.Format(culture, ItemOriginalFormat, e.Title)
            : string.Format(culture, ItemTitleFormat, e.Title, goal.Target);
        return new GoalRow(goal.Id, title, string.Format(culture, ItemProgressFormat, best, goal.Target), Math.Min(1, best / goal.Target), best >= goal.Target - 1e-9,
            e.Type == LibraryItemType.Song ? Strings.GoalSongDetail : Strings.GoalTechniqueDetail);
    }

    private GoalRow TimingGoal(PracticeGoal goal)
    {
        var culture = CultureInfo.CurrentCulture;
        var group = goal.Group ?? InstrumentGroup.Snare;
        var measured = _groupOffsets.GetValueOrDefault(group);
        var mean = measured?.MeanMs;
        return new GoalRow(goal.Id, string.Format(culture, TimingTitleFormat, RunSummaryViewModel.GroupName(group), goal.Target),
            mean is { } m ? LiveFeedbackViewModel.Ms(m) : Strings.GoalNoHits,
            mean is { } within ? Math.Min(1, goal.Target / Math.Max(0.1, Math.Abs(within))) : 0, mean is { } ok && Math.Abs(ok) <= goal.Target,
            Strings.GoalTimingDetail);
    }
}
