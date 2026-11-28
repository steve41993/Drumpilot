using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;

namespace Drumpilot.Data.Tests;

/// <summary>#60: the numbers of the statistics page.</summary>
public sealed class PracticeStatisticsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "data", DrumpilotDb.FileName);

    public PracticeStatisticsTests() => DrumpilotDb.Migrate(DbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static DateTimeOffset Local(int day, int hour = 18) => new(new DateTime(2026, 11, day, hour, 0, 0, DateTimeKind.Local));

    private static PracticeRun Run(int day, int minutes, int notes, int hits, double? mean) => new()
    {
        Title = "Groove", Difficulty = "Normal", Settings = "{}", StartedAt = Local(day).AddMinutes(-minutes), EndedAt = Local(day),
        Notes = notes, Perfect = hits, Missed = notes - hits, MeanOffsetMs = mean,
    };

    [Fact]
    public void Totals_weigh_accuracy_by_notes_and_the_offset_by_hits()
    {
        var totals = PracticeStatistics.Totals([Run(1, 10, 100, 90, -10), Run(1, 5, 50, 50, 5), Run(3, 15, 50, 40, null)]);
        (totals.Seconds, totals.Days, totals.Runs).ShouldBe((1800.0, 2, 3));
        totals.Accuracy!.Value.ShouldBe(180 / 200.0, 1e-9);
        totals.MeanOffsetMs!.Value.ShouldBe((-10 * 90 + 5 * 50) / 140.0, 1e-9); // the run without offsets does not count
        PracticeStatistics.Totals([]).ShouldBe(new PeriodTotals(0, 0, 0, null, null));
    }

    [Fact]
    public void Every_day_of_the_period_is_a_point()
    {
        var days = PracticeStatistics.Days([Run(1, 10, 10, 9, 0), Run(3, 20, 10, 5, 4), Run(9, 1, 1, 1, 0)], new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 4));
        days.Select(d => (d.Day.Day, d.Minutes, d.Accuracy)).ShouldBe([(1, 10.0, (double?)0.9), (2, 0, null), (3, 20, 0.5), (4, 0, null)]);
    }

    [Fact]
    public void A_new_best_clean_tempo_is_kept_in_its_history()
    {
        var library = new LibraryRepository(DbPath);
        var history = new HistoryRepository(DbPath);
        var id = library.Add(new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique, 100);
        library.RecordCleanTempo(id, 80);
        library.RecordCleanTempo(id, 75); // not a new best
        library.RecordCleanTempo(id, 85);
        var tempos = history.CleanTempos(id);
        tempos.Select(t => t.Bpm).ShouldBe([80.0, 85.0]);
        PracticeStatistics.BestAt(tempos, tempos[0].At.AddTicks(-1)).ShouldBeNull();
        PracticeStatistics.BestAt(tempos, tempos[1].At).ShouldBe(85);
        library.Delete(id);
        history.CleanTempos().ShouldBeEmpty();
    }
}

/// <summary>#61: streaks and goals.</summary>
public sealed class GoalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "data", DrumpilotDb.FileName);

    public GoalTests() => DrumpilotDb.Migrate(DbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static DateOnly D(int day) => new(2026, 11, day);

    [Fact]
    public void A_streak_counts_days_in_a_row_up_to_today_or_yesterday()
    {
        Streak.Of([D(1), D(2), D(3), D(5), D(6)], D(6)).ShouldBe(new Streak(2, 3));
        Streak.Of([D(1), D(2), D(3), D(5), D(6)], D(7)).ShouldBe(new Streak(2, 3)); // today is still open
        Streak.Of([D(1), D(2), D(3), D(5), D(6)], D(8)).ShouldBe(new Streak(0, 3));
        Streak.Of([D(3), D(3), D(4)], D(4)).ShouldBe(new Streak(2, 2)); // several runs a day
        Streak.Of([], D(4)).ShouldBe(new Streak(0, 0));
    }

    [Fact]
    public void Goals_are_added_in_order_and_go_with_their_item()
    {
        var goals = new GoalRepository(DbPath);
        var library = new LibraryRepository(DbPath);
        var item = library.Add(new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique, 100);
        var daily = goals.Add(GoalKind.DailyMinutes, 30, itemId: item); // the item is ignored for a time goal
        goals.Add(GoalKind.ItemTempo, 120, itemId: item);
        goals.Add(GoalKind.GroupTiming, 5);
        goals.List().Select(g => (g.Kind, g.Target, g.LibraryItemId, g.Group)).ShouldBe([
            (GoalKind.DailyMinutes, 30.0, (int?)null, (InstrumentGroup?)null), (GoalKind.ItemTempo, 120, item, null), (GoalKind.GroupTiming, 5, null, InstrumentGroup.Snare)]);
        library.Delete(item);
        goals.List().Count.ShouldBe(2);
        goals.Remove(daily).ShouldBeTrue();
        goals.List().Single().Kind.ShouldBe(GoalKind.GroupTiming);
    }
}
