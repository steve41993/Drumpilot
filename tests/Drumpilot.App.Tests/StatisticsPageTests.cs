using System.Globalization;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#60: the statistics page (mockup 11) from stored runs.</summary>
public sealed class StatisticsPageTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 30, 20, 0, 0, DateTimeKind.Local);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;
    private readonly StatisticsPageViewModel _page;

    public StatisticsPageTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        _library = TestLibrary.Create(_dir);
        _page = new StatisticsPageViewModel(_library, () => Today);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private Task<int> Item(string title, LibraryItemType type = LibraryItemType.Technique) =>
        _library.AddAsync(new Song { Metadata = new SongMetadata(title), Measures = [SampleSongs.Groove()] }, type);

    // A run that ended `daysAgo` days before today, `minutes` long, with `hits` of 10 notes and a mean offset.
    private Task<int> Run(int? item, int daysAgo, int minutes, int hits, double mean)
    {
        var end = new DateTimeOffset(Today.AddDays(-daysAgo));
        var metrics = new RunMetrics(10, hits, 0, 0, 10 - hits, 0, hits / 10.0, 10.0 * hits, mean, 5);
        return _library.RecordRunAsync(new RunRecord(item, "Groove", end.AddMinutes(-minutes), end, RunMode.Practice, 90, "Normal", Strictness.Lenient, 0,
            true, "{}", metrics, []));
    }

    [Fact]
    public async Task The_kpis_compare_the_period_with_the_one_before()
    {
        var a = await Item("Single strokes");
        await Run(a, 1, 30, 9, -10); // this week
        await Run(a, 3, 30, 10, 0);
        await Run(a, 10, 20, 6, 20); // the week before
        await _page.RefreshAsync();
        _page.SelectedRange = _page.Ranges[0]; // 7 days

        (_page.PracticeTime, _page.Sessions, _page.Accuracy).ShouldBe(("1 h 00", "2", "95 %"));
        (_page.PracticeTimeChange, _page.PracticeTimeUp).ShouldBe(("▲ 200 % vs previous 7 days", true));
        (_page.SessionsChange, _page.AccuracyChange).ShouldBe(("▲ 1", "▲ 35 pts"));
        _page.MinuteBars.Count.ShouldBe(7);
        _page.MinuteBars.Count(b => b.Height > 0).ShouldBe(2);
        _page.AccuracyPath.ShouldStartWith("M");
        _page.DateLabels[0].Text.ShouldBe("Nov 24");
        // #154: the bars have a legend entry, their minutes and a tooltip; the chart is as wide as the card.
        _page.MinutesLegend.ShouldBe("minutes practised (tallest bar 30 min)");
        var bar = _page.MinuteBars.Last(b => b.Height > 0);
        (bar.Label, bar.Tip).ShouldBe(("30", "Nov 29: 30 min · 90 % · −10 ms"));
        _page.SetChartWidth(960);
        _page.ChartWidth.ShouldBe(960);
        _page.MinuteBars[^1].X.ShouldBeGreaterThan(800);

        _page.SelectedRange = _page.Ranges[3]; // all
        (_page.PracticeTime, _page.Sessions, _page.PracticeTimeChange).ShouldBe(("1 h 20", "3", ""));
    }

    [Fact]
    public async Task A_few_sessions_fill_the_chart_with_markers_joined_by_lines()
    {
        // #168: three sessions in 30 days were three tiny dots crowded at the right edge, no line between them.
        var a = await Item("Single strokes");
        await Run(a, 9, 30, 6, 10);
        await Run(a, 5, 20, 8, -5);
        await Run(a, 3, 10, 9, 0);
        await _page.RefreshAsync(); // 30 days
        _page.SetChartWidth(1000);

        _page.MinuteBars.Count.ShouldBe(10); // from the first session (Nov 21) to today, not the whole 30 days
        _page.DateLabels[0].Text.ShouldBe("Nov 21");
        _page.DateLabels[^1].Text.ShouldBe("Nov 30");
        _page.DateLabels.Select(l => l.X).Zip(_page.DateLabels.Select(l => l.X).Skip(1), (x, next) => Math.Round(next - x)).Distinct().Count().ShouldBe(1); // evenly
        _page.AccuracyPoints.Count.ShouldBe(3);
        _page.OffsetPoints.Count.ShouldBe(3);
        _page.AccuracyPoints[1].Tip.ShouldBe("Nov 25: 20 min · 80 % · −5 ms"); // hover a marker: the day's values
        _page.AccuracyPath.Count(c => c == 'M').ShouldBe(1); // one line across the days without practice
        _page.AccuracyPath.Count(c => c == 'L').ShouldBe(2);

        await Run(a, 1, 5, 9, 0);
        await _page.RefreshAsync();
        _page.SelectedRange = _page.Ranges[0]; // 7 days: a week shown even when it began with a session
        _page.MinuteBars.Count.ShouldBe(7);
    }

    [Fact]
    public async Task The_best_clean_tempo_per_item_and_over_time()
    {
        var a = await Item("Single strokes");
        var song = await Item("Midnight Drive", LibraryItemType.Song);
        await _library.SetBpmGoalAsync(a, 120);
        await _library.RecordCleanTempoAsync(a, 96);
        await Run(a, 0, 10, 10, 0);
        await Run(song, 0, 5, 8, 0);
        await _page.RefreshAsync();

        _page.ItemChoices.Select(c => c.Label).ShouldBe(["All items", "Midnight Drive", "Single strokes"]);
        var row = _page.TempoRows.Single(); // only items with a best clean tempo and a goal
        (row.Title, row.TempoText, row.ChangeText, row.Share).ShouldBe(("Single strokes", "96 / 120 BPM", "new", 0.8));
        _page.ShowsTempoChart.ShouldBeFalse();

        await _page.ShowItemAsync(a); // the library's "History"
        _page.SelectedItem!.Label.ShouldBe("Single strokes");
        (_page.ShowsTempoChart, _page.TempoTitle).ShouldBe((true, "Best clean tempo over time · Single strokes"));
        _page.TempoPath.ShouldContain("L480,");
        _page.HasGoalLine.ShouldBeTrue();
        (_page.PracticeTime, _page.Sessions).ShouldBe(("10 min", "1"));
    }

    [Fact]
    public async Task Without_runs_the_page_says_so()
    {
        await _page.RefreshAsync();
        (_page.HasRuns, _page.PracticeTime, _page.Accuracy, _page.HasTempoRows).ShouldBe((false, "0 min", "—", false));
    }
}

/// <summary>#61: goals, streak, calendar and milestones on the statistics page.</summary>
public sealed class StatisticsGoalsTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 30, 20, 0, 0, DateTimeKind.Local);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;
    private readonly StatisticsPageViewModel _page;

    public StatisticsGoalsTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        _library = TestLibrary.Create(_dir);
        _page = new StatisticsPageViewModel(_library, () => Today);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private Task<int> Run(int? item, int daysAgo, int minutes, double snareOffset)
    {
        var end = new DateTimeOffset(Today.AddDays(-daysAgo));
        var hit = new HitRecord(Rating.Perfect, JudgementReason.None, 0, 0, DrumInstrument.Snare, DrumInstrument.Snare, Zone.Default, 38, 100, null, 1000, snareOffset);
        return _library.RecordRunAsync(new RunRecord(item, "Groove", end.AddMinutes(-minutes), end, RunMode.Practice, 90, "Normal", Strictness.Lenient, 0, true, "{}",
            new RunMetrics(1, 1, 0, 0, 0, 0, 1, 100, snareOffset, 0), [hit]));
    }

    [Fact]
    public async Task Goals_show_their_progress_and_the_calendar_the_minutes()
    {
        var song = await _library.AddAsync(new Song { Metadata = new SongMetadata("Midnight Drive"), InitialTempoBpm = 92, Measures = [SampleSongs.Groove()] },
            LibraryItemType.Song);
        await _library.RecordCleanTempoAsync(song, 74);
        await Run(song, 0, 18, -15);
        await Run(song, 1, 40, -9);
        await Run(song, 2, 5, -12);
        await _library.AddGoalAsync(GoalKind.DailyMinutes, 30);
        await _library.AddGoalAsync(GoalKind.ItemTempo, 92, song);
        await _library.AddGoalAsync(GoalKind.GroupTiming, 5, group: InstrumentGroup.Snare);
        await _page.RefreshAsync();

        (_page.StreakText, _page.StreakBest).ShouldBe(("3 days", "best: 3 days"));
        _page.Goals.Select(g => (g.Title, g.ProgressText, g.Reached)).ShouldBe([
            ("Daily practice 30 min", "18 / 30 today", false),
            ("Midnight Drive at original tempo", "74 / 92", false),
            ("Snare mean offset within ±5 ms", "−12 ms", false), // −15, −9, −12 over the last 7 days
        ]);
        _page.Goals[0].Share.ShouldBe(0.6, 1e-9);
        _page.Calendar.Count.ShouldBe(30);
        _page.Calendar.TakeLast(3).Select(d => d.Level).ShouldBe([1, 4, 3]); // 5 min, 40 min, 18 min of 30
        _page.HasMilestones.ShouldBeFalse();

        await _library.RecordCleanTempoAsync(song, 92);
        await _page.RefreshAsync();
        _page.Goals[1].Reached.ShouldBeTrue();
        _page.Milestones.Single().ShouldStartWith("✓ Midnight Drive mastered at original tempo · ");

        await _page.RemoveGoalCommand.ExecuteAsync(_page.Goals[0]);
        await _page.RefreshAsync();
        _page.Goals.Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_goal_is_added_from_the_form()
    {
        var song = await _library.AddAsync(new Song { Metadata = new SongMetadata("Midnight Drive"), InitialTempoBpm = 92, Measures = [SampleSongs.Groove()] },
            LibraryItemType.Song);
        await _page.RefreshAsync();
        _page.AddGoalCommand.CanExecute(null).ShouldBeFalse();
        _page.NewGoalKind = _page.GoalKinds.Single(k => k.Kind == GoalKind.ItemTempo);
        _page.AddGoalCommand.CanExecute(null).ShouldBeFalse(); // which item?
        _page.NewGoalItem = _page.GoalItems.Single(i => i.ItemId == song);
        (_page.NewGoalTarget, _page.NewGoalUnit).ShouldBe((92m, "BPM")); // its goal tempo
        await _page.AddGoalCommand.ExecuteAsync(null);
        await _page.RefreshAsync();
        _page.Goals.Single().Title.ShouldBe("Midnight Drive at original tempo");
    }
}

/// <summary>Owner feedback: the practice time counts on while a run plays.</summary>
public sealed class StatisticsLiveTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 30, 20, 0, 0, DateTimeKind.Local);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;
    private readonly StatisticsPageViewModel _page;
    private DateTime _now = Today;

    public StatisticsLiveTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        _library = TestLibrary.Create(_dir);
        _page = new StatisticsPageViewModel(_library, () => _now);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    public async Task A_run_being_played_counts_before_it_is_stored()
    {
        await _library.AddGoalAsync(GoalKind.DailyMinutes, 30);
        await _library.RecordRunAsync(new RunRecord(null, "Groove", new DateTimeOffset(Today.AddMinutes(-30)), new DateTimeOffset(Today.AddMinutes(-20)),
            RunMode.Perform, 90, "Pro", Strictness.Lenient, 0, true, "{}", new RunMetrics(10, 10, 0, 0, 0, 0, 1, 100, 0, 0), []));
        await _page.RefreshAsync();
        (_page.PracticeTime, _page.Goals[0].ProgressText).ShouldBe(("10 min", "10 / 30 today")); // Perform counts as practice time

        (DateTimeOffset, int?)? live = (new DateTimeOffset(Today), null);
        _page.LiveRun = () => live;
        _now = Today.AddMinutes(5);
        _page.UpdateLive();
        (_page.PracticeTime, _page.Goals[0].ProgressText).ShouldBe(("15 min", "15 / 30 today"));
        _now = Today.AddMinutes(25);
        _page.UpdateLive();
        (_page.PracticeTime, _page.Goals[0].Reached).ShouldBe(("35 min", true));

        live = null; // stopped; the stored run comes with the next refresh
        _page.UpdateLive();
        _page.PracticeTime.ShouldBe("10 min");
    }
}
