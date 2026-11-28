using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>A period of the statistics: the last 7, 30 or 90 days, or everything (null).</summary>
public sealed record StatsRange(string Label, int? Days);

/// <summary>"All items" (null) or one library item that was practised.</summary>
public sealed record StatsItemChoice(int? ItemId, string Label);

/// <summary>A bar of the chart: the minutes practised on a day (or week); its tooltip, and its minutes above it when there is room (#154).</summary>
public sealed record ChartBar(double X, double Width, double Height, string Tip, string Label);

/// <summary>A marker of a day (or week) on a line of the chart, with the day's values as its tooltip (#168).</summary>
public sealed record ChartPoint(double X, double Y, string Tip)
{
    public const double Size = 10;

    public double Left => X - Size / 2;

    public double Top => Y - Size / 2;
}

/// <summary>A date under the chart, centred on <see cref="X"/>.</summary>
public sealed record ChartLabel(double X, string Text)
{
    public const double Width = 60;

    public double Left => X - Width / 2;
}

/// <summary>A row of "Best clean tempo per item" (mockup 11): progress towards the goal and the change in the period.</summary>
public sealed record TempoRow(int ItemId, string Title, string TypeText, bool IsTechnique, double Share, string TempoText, bool Reached, string ChangeText,
    bool IsUp);

/// <summary>
/// Statistics (#60, mockup 11): practice time, practice days, accuracy and goals of a period, with the change against the period
/// before; accuracy and mean offset per day over minutes practised; the best clean tempo per item and its change, and for one item
/// the best clean tempo over time. Everything comes from the stored runs (#57) and the best clean tempo history.
/// </summary>
public sealed partial class StatisticsPageViewModel : PageViewModel
{
    /// <summary>The width of the plots: the card's, set by the view (#154); 480 until it is known.</summary>
    public double ChartWidth { get; private set; } = 480;

    /// <summary>The view reports the plot's width (#154): the charts are drawn again for it.</summary>
    public void SetChartWidth(double width)
    {
        width = Math.Max(240, Math.Floor(width));
        if (Math.Abs(width - ChartWidth) < 1)
            return;
        ChartWidth = width;
        OnPropertyChanged(nameof(ChartWidth));
        Compute();
    }

    public const double ChartHeight = 180;

    private static readonly CompositeFormat HoursFormat = CompositeFormat.Parse(Strings.StatsHours);
    private static readonly CompositeFormat MinutesFormat = CompositeFormat.Parse(Strings.StatsMinutes);
    private static readonly CompositeFormat MinutesLegendFormat = CompositeFormat.Parse(Strings.StatsLegendMinutes);
    private static readonly CompositeFormat DayTipFormat = CompositeFormat.Parse(Strings.StatsDayTip);
    private static readonly CompositeFormat WeekTipFormat = CompositeFormat.Parse(Strings.StatsWeekTip);
    private static readonly CompositeFormat ChangePercentFormat = CompositeFormat.Parse(Strings.StatsChangePercent);
    private static readonly CompositeFormat ChangeCountFormat = CompositeFormat.Parse(Strings.StatsChangeCount);
    private static readonly CompositeFormat ChangePointsFormat = CompositeFormat.Parse(Strings.StatsChangePoints);
    private static readonly CompositeFormat GoalsDetailFormat = CompositeFormat.Parse(Strings.StatsGoalsDetail);
    private static readonly CompositeFormat TempoFormat = CompositeFormat.Parse(Strings.StatsTempo);
    private static readonly CompositeFormat BpmChangeFormat = CompositeFormat.Parse(Strings.StatsBpmChange);
    private static readonly CompositeFormat DaysFormat = CompositeFormat.Parse(Strings.StatsDays);
    private static readonly CompositeFormat TempoOverTimeFormat = CompositeFormat.Parse(Strings.StatsTempoOverTime);

    private readonly LibraryService _library;
    private readonly Func<DateTime> _now;
    private IReadOnlyList<PracticeRun> _runs = [];
    private IReadOnlyList<CleanTempo> _tempos = [];
    private IReadOnlyList<LibraryEntry> _entries = [];
    private bool _filling;

    public StatisticsPageViewModel(LibraryService library, Func<DateTime>? now = null) : base(Strings.NavStatistics, CommandScope.Global)
    {
        _library = library;
        _now = now ?? (() => DateTime.Now);
        _selectedRange = Ranges[1];
        _selectedItem = ItemChoices[0];
        _library.WhenChanged(RefreshAsync);
    }

    /// <summary>The run being played (set by the main window from the play view): its time counts live, before it is stored.</summary>
    public Func<(DateTimeOffset StartedAt, int? ItemId)?>? LiveRun { get; set; }

    private bool _wasLive;

    /// <summary>The stored runs and the one being played, as far as it went (time only: it has no notes yet).</summary>
    private IReadOnlyList<PracticeRun> Runs => LiveRun?.Invoke() is { } live
        ? [.. _runs, new PracticeRun
        {
            Title = "", Difficulty = "", Settings = "", LibraryItemId = live.ItemId, StartedAt = live.StartedAt,
            EndedAt = new DateTimeOffset(_now()),
        }]
        : _runs;

    /// <summary>
    /// Called every second (by the main window): while a run plays, the practice time, today's goals and the calendar count on
    /// (#61 feedback: the practice time updates live), and once more when it ended until the stored run comes in.
    /// </summary>
    public void UpdateLive()
    {
        var live = LiveRun?.Invoke() is not null;
        if (!live && !_wasLive)
            return;
        _wasLive = live;
        lock (ItemChoices)
        {
            Compute();
            ComputeGoals();
        }
    }

    public IReadOnlyList<StatsRange> Ranges { get; } =
    [
        new(string.Format(CultureInfo.CurrentCulture, DaysFormat, 7), 7),
        new(string.Format(CultureInfo.CurrentCulture, DaysFormat, 30), 30),
        new(string.Format(CultureInfo.CurrentCulture, DaysFormat, 90), 90),
        new(Strings.StatsAll, null),
    ];

    public ObservableCollection<StatsItemChoice> ItemChoices { get; } = [new(null, Strings.StatsAllItems)];

    [ObservableProperty]
    private StatsRange _selectedRange;

    [ObservableProperty]
    private StatsItemChoice? _selectedItem;

    partial void OnSelectedRangeChanged(StatsRange value) => Compute();

    partial void OnSelectedItemChanged(StatsItemChoice? value)
    {
        if (!_filling)
            Compute();
    }

    [ObservableProperty] private bool _hasRuns;
    [ObservableProperty] private string _practiceTime = "—";
    [ObservableProperty] private string _practiceTimeChange = "";
    [ObservableProperty] private bool _practiceTimeUp;
    [ObservableProperty] private string _sessions = "0";
    [ObservableProperty] private string _sessionsChange = "";
    [ObservableProperty] private bool _sessionsUp;
    [ObservableProperty] private string _accuracy = "—";
    [ObservableProperty] private string _accuracyChange = "";
    [ObservableProperty] private bool _accuracyUp;
    [ObservableProperty] private string _goalsReached = "0";
    [ObservableProperty] private string _goalsDetail = "";

    // The chart: accuracy (left axis, from AccuracyFloor to 100 %) and mean offset (right axis, ±OffsetRange) per day, minutes as bars.
    [ObservableProperty] private string _accuracyPath = "";
    [ObservableProperty] private string _offsetPath = "";
    /// <summary>"minutes practised (tallest bar 45 min)": the bars' entry in the legend (#154).</summary>
    [ObservableProperty] private string _minutesLegend = "";
    [ObservableProperty] private IReadOnlyList<ChartBar> _minuteBars = [];
    [ObservableProperty] private IReadOnlyList<ChartPoint> _accuracyPoints = [];
    [ObservableProperty] private IReadOnlyList<ChartPoint> _offsetPoints = [];
    [ObservableProperty] private IReadOnlyList<ChartLabel> _dateLabels = [];
    [ObservableProperty] private double _accuracyFloor = 70;
    [ObservableProperty] private double _offsetRange = 20;

    public static string AccuracyTopLabel => "100%";
    public string AccuracyMidLabel => Math.Round((100 + AccuracyFloor) / 2).ToString(CultureInfo.CurrentCulture) + "%";
    public string AccuracyBottomLabel => AccuracyFloor.ToString(CultureInfo.CurrentCulture) + "%";
    public string OffsetTopLabel => "+" + OffsetRange.ToString(CultureInfo.CurrentCulture);
    public string OffsetBottomLabel => "−" + OffsetRange.ToString(CultureInfo.CurrentCulture);

    partial void OnAccuracyFloorChanged(double value)
    {
        OnPropertyChanged(nameof(AccuracyMidLabel));
        OnPropertyChanged(nameof(AccuracyBottomLabel));
    }

    partial void OnOffsetRangeChanged(double value)
    {
        OnPropertyChanged(nameof(OffsetTopLabel));
        OnPropertyChanged(nameof(OffsetBottomLabel));
    }

    public ObservableCollection<TempoRow> TempoRows { get; } = [];

    [ObservableProperty] private bool _hasTempoRows;

    // One item: its best clean tempo over the period as a step line.
    [ObservableProperty] private bool _showsTempoChart;
    [ObservableProperty] private string _tempoPath = "";
    [ObservableProperty] private string _tempoTitle = "";
    [ObservableProperty] private string _tempoTopLabel = "";
    [ObservableProperty] private string _tempoBottomLabel = "";
    [ObservableProperty] private bool _hasGoalLine;
    [ObservableProperty] private double _goalY;

    /// <summary>Library calls in flight; the dev bridge waits for them before a screenshot.</summary>
    public bool IsLoading => _loading > 0;

    private int _loading;

    private int _refreshVersion;
    private int _shownVersion;

    public async Task RefreshAsync()
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        IReadOnlyList<PracticeRun> runs;
        IReadOnlyList<CleanTempo> tempos;
        IReadOnlyList<LibraryEntry> entries;
        (IReadOnlyList<PracticeGoal> Goals, Dictionary<Core.Music.InstrumentGroup, (double MeanMs, int Hits)?> Offsets) goals;
        Interlocked.Increment(ref _loading);
        try
        {
            runs = await _library.RunsAsync();
            tempos = await _library.CleanTemposAsync();
            entries = await _library.ListAsync();
            goals = await LoadGoalsAsync();
        }
        finally
        {
            Interlocked.Decrement(ref _loading);
        }
        // An older refresh than the one shown is dropped. Without a UI thread (tests) two refreshes can finish at once: one at a time.
        lock (ItemChoices)
        {
            if (version < _shownVersion)
                return;
            _shownVersion = version;
            (_runs, _tempos, _entries) = (runs, tempos, entries);
            (_goals, _groupOffsets) = goals;
            FillItems();
            Compute();
            ComputeGoals();
        }
    }

    /// <summary>The library's "History" (#60): the statistics of one item.</summary>
    public async Task ShowItemAsync(int itemId)
    {
        await RefreshAsync();
        SelectedItem = ItemChoices.FirstOrDefault(c => c.ItemId == itemId) ?? SelectedItem;
    }

    private void FillItems()
    {
        var selected = SelectedItem?.ItemId;
        var practised = _runs.Select(r => r.LibraryItemId).Concat(_tempos.Select(t => (int?)t.LibraryItemId)).OfType<int>().ToHashSet();
        _filling = true;
        try
        {
            while (ItemChoices.Count > 1)
                ItemChoices.RemoveAt(1);
            foreach (var e in _entries.Where(e => practised.Contains(e.Id)).OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase))
                ItemChoices.Add(new StatsItemChoice(e.Id, e.Title));
            SelectedItem = ItemChoices.FirstOrDefault(c => c.ItemId == selected) ?? ItemChoices[0];
        }
        finally
        {
            _filling = false;
        }
    }

    private void Compute()
    {
        var culture = CultureInfo.CurrentCulture;
        var today = DateOnly.FromDateTime(_now());
        var item = SelectedItem?.ItemId;
        var all = Runs;
        var runs = item is { } id ? all.Where(r => r.LibraryItemId == id).ToList() : all.ToList();
        HasRuns = runs.Count > 0;
        var first = runs.Count == 0 ? today : runs.Min(PracticeStatistics.DayOf);
        var from = SelectedRange.Days is { } days ? today.AddDays(1 - days) : first;
        var now = PracticeStatistics.Totals(PracticeStatistics.Between(runs, from, today));
        PeriodTotals? before = SelectedRange.Days is { } d ? PracticeStatistics.Totals(PracticeStatistics.Between(runs, from.AddDays(-d), from.AddDays(-1))) : null;

        // KPIs, with the change against the period before (not for "All").
        PracticeTime = Duration(now.Seconds);
        (PracticeTimeChange, PracticeTimeUp) = before is { Seconds: > 0 } b
            ? Change(string.Format(culture, ChangePercentFormat, Arrow(now.Seconds - b.Seconds), Math.Abs(Math.Round(100 * (now.Seconds - b.Seconds) / b.Seconds)),
                SelectedRange.Days), now.Seconds >= b.Seconds)
            : ("", false);
        Sessions = now.Days.ToString(culture);
        (SessionsChange, SessionsUp) = before is { Runs: > 0 } bs
            ? Change(string.Format(culture, ChangeCountFormat, Arrow(now.Days - bs.Days), Math.Abs(now.Days - bs.Days)), now.Days >= bs.Days)
            : ("", false);
        Accuracy = now.Accuracy is { } a ? RunSummaryViewModel.Percent(100 * a) : "—";
        (AccuracyChange, AccuracyUp) = now.Accuracy is { } na && before?.Accuracy is { } ba
            ? Change(string.Format(culture, ChangePointsFormat, Arrow(na - ba), Math.Abs(Math.Round(100 * (na - ba)))), na >= ba)
            : ("", false);
        var reached = _entries.Where(e => e.GoalReached && (item is null || e.Id == item)).ToList();
        GoalsReached = reached.Count.ToString(culture);
        GoalsDetail = string.Format(culture, GoalsDetailFormat, reached.Count(e => e.Type == LibraryItemType.Technique), reached.Count(e => e.Type == LibraryItemType.Song));

        // Accuracy & timing over time: a week per point when the period is long.
        var points = PracticeStatistics.Days(runs, from, today);
        // #168: from the first day with practice (a week at least), not from the period's start: a few sessions fill the chart.
        var firstPractised = points.ToList().FindIndex(p => p.Minutes > 0 || p.Accuracy is not null);
        if (firstPractised > 0)
            points = [.. points.Skip(Math.Min(firstPractised, Math.Max(0, points.Count - 7)))];
        var weekly = points.Count > 120;
        if (weekly)
            points = points.Chunk(7).Select(w => new DayPoint(w[0].Day, w.Sum(p => p.Minutes),
                w.Any(p => p.Accuracy is not null) ? w.Where(p => p.Accuracy is not null).Average(p => p.Accuracy!.Value) : null,
                w.Any(p => p.MeanOffsetMs is not null) ? w.Where(p => p.MeanOffsetMs is not null).Average(p => p.MeanOffsetMs!.Value) : null)).ToList();
        var lowest = points.Where(p => p.Accuracy is not null).Select(p => p.Accuracy!.Value).DefaultIfEmpty(1).Min();
        AccuracyFloor = Math.Min(70, Math.Floor(100 * lowest / 10) * 10);
        OffsetRange = Math.Max(20, Math.Ceiling(points.Where(p => p.MeanOffsetMs is not null).Select(p => Math.Abs(p.MeanOffsetMs!.Value)).DefaultIfEmpty(0).Max() / 10) * 10);
        var step = ChartWidth / Math.Max(1, points.Count);
        double X(int i) => (i + 0.5) * step;
        AccuracyPoints = [.. points.Select((p, i) => p.Accuracy is { } acc
            ? new ChartPoint(X(i), ChartHeight * (1 - (100 * acc - AccuracyFloor) / (100 - AccuracyFloor)), DayTip(p, weekly)) : null).OfType<ChartPoint>()];
        OffsetPoints = [.. points.Select((p, i) => p.MeanOffsetMs is { } o
            ? new ChartPoint(X(i), ChartHeight / 2 - Math.Clamp(o, -OffsetRange, OffsetRange) / OffsetRange * ChartHeight / 2, DayTip(p, weekly)) : null).OfType<ChartPoint>()];
        AccuracyPath = Line(AccuracyPoints);
        OffsetPath = Line(OffsetPoints);
        var most = Math.Max(1, points.Max(p => p.Minutes));
        var labelled = step >= 34; // room for the minutes above each bar
        MinuteBars = points.Select((p, i) => new ChartBar(X(i) - step * 0.3, step * 0.6, p.Minutes <= 0 ? 0 : Math.Max(2, 0.5 * ChartHeight * p.Minutes / most),
            DayTip(p, weekly), labelled && p.Minutes > 0 ? (p.Minutes < 1 ? "<1" : Math.Round(p.Minutes).ToString(culture)) : "")).ToList();
        MinutesLegend = string.Format(culture, MinutesLegendFormat, Math.Round(most));
        // Every day (or week) that has room for its date, else every n-th, counted back from the last (#168: evenly spaced dates).
        var every = Math.Max(1, (int)Math.Ceiling(ChartLabel.Width * 1.2 / step));
        DateLabels = Enumerable.Range(0, points.Count).Where(i => (points.Count - 1 - i) % every == 0)
            .Select(i => new ChartLabel(Math.Clamp(X(i), ChartLabel.Width / 2, ChartWidth - ChartLabel.Width / 2), points[i].Day.ToString("MMM d", CultureInfo.InvariantCulture))).ToList(); // English like the UI

        // Best clean tempo per item: towards the goal, and how far it moved in the period.
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue));
        TempoRows.Clear();
        foreach (var e in _entries.Where(e => e.BestCleanBpm is not null && e.GoalTempo is not null && (item is null || e.Id == item))
                     .OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var history = _tempos.Where(t => t.LibraryItemId == e.Id).ToList();
            var was = PracticeStatistics.BestAt(history, start.AddTicks(-1));
            var gained = e.BestCleanBpm!.Value - (was ?? 0);
            var change = was is null ? (history.Count > 0 && history[0].At >= start ? Strings.StatsNew : "—")
                : gained > 0 ? string.Format(culture, BpmChangeFormat, gained) : "—";
            TempoRows.Add(new TempoRow(e.Id, e.Title, e.Type == LibraryItemType.Technique ? Strings.TypeTechnique : Strings.TypeSong, e.Type == LibraryItemType.Technique,
                Math.Min(1, e.BestCleanBpm.Value / e.GoalTempo!.Value),
                string.Format(culture, TempoFormat, e.BestCleanBpm.Value, e.GoalTempo.Value) + (e.GoalReached ? " ✓" : ""), e.GoalReached, change,
                change != "—"));
        }
        HasTempoRows = TempoRows.Count > 0;

        // One item: its best clean tempo over the period (a step line), the goal as a dashed line.
        var entry = item is { } one ? _entries.FirstOrDefault(e => e.Id == one) : null;
        var steps = item is { } only ? _tempos.Where(t => t.LibraryItemId == only).ToList() : [];
        ShowsTempoChart = entry is not null && steps.Count > 0;
        if (ShowsTempoChart)
        {
            TempoTitle = string.Format(culture, TempoOverTimeFormat, entry!.Title);
            var bpms = steps.Select(s => s.Bpm).Append(entry.GoalTempo ?? steps[^1].Bpm).ToList();
            var (low, high) = (Math.Floor((bpms.Min() - 5) / 10) * 10, Math.Ceiling((bpms.Max() + 5) / 10) * 10);
            (TempoBottomLabel, TempoTopLabel) = (low.ToString(culture), high.ToString(culture));
            double Y(double bpm) => ChartHeight * (1 - (bpm - low) / (high - low));
            var span = (today.ToDateTime(TimeOnly.MaxValue) - from.ToDateTime(TimeOnly.MinValue)).TotalSeconds;
            double Xt(DateTimeOffset at) => Math.Clamp((at.LocalDateTime - from.ToDateTime(TimeOnly.MinValue)).TotalSeconds / span, 0, 1) * ChartWidth;
            var path = new StringBuilder();
            var bpm = PracticeStatistics.BestAt(steps, start.AddTicks(-1));
            if (bpm is { } initial)
                path.Append(CultureInfo.InvariantCulture, $"M0,{Y(initial):0.#}");
            foreach (var s in steps.Where(s => s.At >= start))
            {
                var x = Xt(s.At);
                if (bpm is { } previous)
                    path.Append(CultureInfo.InvariantCulture, $" L{x:0.#},{Y(previous):0.#} L{x:0.#},{Y(s.Bpm):0.#}");
                else
                    path.Append(CultureInfo.InvariantCulture, $"M{x:0.#},{Y(s.Bpm):0.#}");
                bpm = s.Bpm;
            }
            if (bpm is { } last)
                path.Append(CultureInfo.InvariantCulture, $" L{ChartWidth:0.#},{Y(last):0.#}");
            TempoPath = path.ToString();
            HasGoalLine = entry.GoalTempo is not null;
            GoalY = entry.GoalTempo is { } goal ? Y(goal) : 0;
        }
    }

    // "Nov 7: 23 min · 74 % · −8 ms" (a week: "Week of Nov 7: …") for a bar's tooltip (#154).
    private static string DayTip(DayPoint p, bool weekly)
    {
        var culture = CultureInfo.CurrentCulture;
        var day = p.Day.ToString("MMM d", CultureInfo.InvariantCulture); // English like the UI
        var parts = new List<string> { string.Format(culture, MinutesFormat, Math.Round(p.Minutes)) };
        if (p.Accuracy is { } accuracy)
            parts.Add(RunSummaryViewModel.Percent(100 * accuracy));
        if (p.MeanOffsetMs is { } offset)
            parts.Add(LiveFeedbackViewModel.Ms(offset));
        return string.Format(culture, weekly ? WeekTipFormat : DayTipFormat, day, string.Join(" · ", parts));
    }

    // A line through the days with practice: days without are passed over, so a few sessions still show their trend (#168; it used to
    // break at every such day and leave dots).
    private static string Line(IEnumerable<ChartPoint> points)
    {
        var path = new StringBuilder();
        foreach (var point in points)
            path.Append(path.Length == 0 ? "M" : " L").Append(string.Create(CultureInfo.InvariantCulture, $"{point.X:0.#},{point.Y:0.#}"));
        return path.ToString();
    }

    private static string Arrow(double change) => change >= 0 ? "▲" : "▼";

    private static (string, bool) Change(string text, bool up) => (text, up);

    /// <summary>"11 h 40", "45 min".</summary>
    internal static string Duration(double seconds)
    {
        var minutes = (int)Math.Round(seconds / 60);
        return minutes >= 60
            ? string.Format(CultureInfo.CurrentCulture, HoursFormat, minutes / 60, (minutes % 60).ToString("00", CultureInfo.CurrentCulture))
            : seconds > 0 && minutes == 0 ? Strings.StatsUnderAMinute : string.Format(CultureInfo.CurrentCulture, MinutesFormat, minutes);
    }
}
