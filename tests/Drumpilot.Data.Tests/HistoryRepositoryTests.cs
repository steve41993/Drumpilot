using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;

namespace Drumpilot.Data.Tests;

/// <summary>#57: practice days, runs and their hits.</summary>
public sealed class HistoryRepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Noon = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 11, 6);

    private string DbPath => Path.Combine(_dir, "data", DrumpilotDb.FileName);

    public HistoryRepositoryTests() => DrumpilotDb.Migrate(DbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private HistoryRepository History => new(DbPath);
    private LibraryRepository Library => new(DbPath);

    private int Item() => Library.Add(new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique, 100);

    private static HitRecord Note(Rating rating, double? offset, int bar = 0) => new(rating, JudgementReason.None, bar * 3840, bar, DrumInstrument.Snare,
        rating == Rating.Missed ? null : DrumInstrument.Snare, Zone.Default, rating == Rating.Missed ? null : 38, rating == Rating.Missed ? null : 100, null,
        rating == Rating.Missed ? null : 1000 + offset, offset);

    private static RunRecord Run(int? item, DateTimeOffset end, TimeSpan length, params HitRecord[] hits)
    {
        var accuracy = hits.Count(h => h.Rating is Rating.Perfect or Rating.Early or Rating.Late) / (double)hits.Count(h => h.Rating != Rating.Wrong);
        var metrics = new RunMetrics(hits.Count(h => h.Rating != Rating.Wrong), hits.Count(h => h.Rating == Rating.Perfect), 0, 0,
            hits.Count(h => h.Rating == Rating.Missed), hits.Count(h => h.Rating == Rating.Wrong), accuracy, 80, -3, 4);
        return new RunRecord(item, "Groove", end - length, end, RunMode.Practice, 90, "Normal", Strictness.Lenient, 0, true, "{}", metrics, hits);
    }

    [Fact]
    public void Runs_of_a_day_share_its_session_and_add_up_its_time()
    {
        var item = Item();
        History.Record(Run(item, Noon, TimeSpan.FromMinutes(2), Note(Rating.Perfect, -3), Note(Rating.Missed, null, 1)), Day);
        History.Record(Run(item, Noon.AddHours(1), TimeSpan.FromMinutes(3), Note(Rating.Perfect, 2)), Day);
        History.Record(Run(null, Noon.AddDays(1), TimeSpan.FromMinutes(1), Note(Rating.Perfect, 0)), Day.AddDays(1)); // a song not in the library

        History.Sessions().Select(s => (s.Day, s.PracticeSeconds)).ShouldBe([(Day, 300.0), (Day.AddDays(1), 60.0)]);
        var runs = History.Runs(item);
        runs.Count.ShouldBe(2);
        (runs[0].Notes, runs[0].Perfect, runs[0].Missed, runs[0].Accuracy, runs[0].MeanOffsetMs).ShouldBe((2, 1, 1, 0.5, -3.0));
        History.Runs().Count.ShouldBe(3);

        var hits = History.Hits(runs[0].Id);
        hits.Select(h => (h.Rating, h.Bar, h.MidiNote)).ShouldBe([(Rating.Perfect, (int?)0, (int?)38), (Rating.Missed, 1, null)]);
    }

    [Fact]
    public void A_hit_is_stored_with_every_field()
    {
        // #227: the hits go through a prepared statement, not EF; enums are stored by name, as the model maps them.
        var open = new HitRecord(Rating.Late, JudgementReason.None, 960.5, 2, DrumInstrument.HiHat, DrumInstrument.HiHat, Zone.Edge, 46, 87, true, 1234.5, 12.25);
        var wrong = new HitRecord(Rating.Wrong, JudgementReason.WrongPad, 100, 0, null, DrumInstrument.Crash1, Zone.Default, 49, 120, null, 99, null);
        History.Record(Run(null, Noon, TimeSpan.FromMinutes(1), open, wrong), Day);

        var hits = History.Hits(History.Runs().Single().Id);
        hits.Select(h => new HitRecord(h.Rating, h.Reason, h.Tick, h.Bar, h.Expected, h.Played, h.Zone, h.MidiNote, h.Velocity, h.HiHatOpen, h.TimeMs, h.OffsetMs))
            .ShouldBe([open, wrong]);
    }

    [Fact]
    public void The_library_knows_when_an_item_was_last_practised()
    {
        var (a, b) = (Item(), Item());
        History.Record(Run(a, Noon, TimeSpan.FromMinutes(1), Note(Rating.Perfect, 0), Note(Rating.Missed, null)), Day);
        History.Record(Run(a, Noon.AddDays(2), TimeSpan.FromMinutes(1), Note(Rating.Perfect, 0)), Day.AddDays(2));
        History.Record(Run(a, Noon.AddDays(2).AddMinutes(5), TimeSpan.FromMinutes(1), Note(Rating.Perfect, 0), Note(Rating.Missed, null)), Day.AddDays(2));

        var practice = Library.Find(a)!.Practice!;
        (practice.Runs, practice.Days, practice.LastPractisedAt, practice.LastAccuracy, practice.LastDifficulty).ShouldBe((3, 2, Noon.AddDays(2).AddMinutes(5), 0.5, "Normal"));
        Library.Find(b)!.Practice.ShouldBeNull();
        Library.List().Single(e => e.Id == a).Practice.ShouldBe(practice);
    }

    [Fact]
    public void Deleting_an_item_keeps_its_runs_for_the_practice_time()
    {
        var item = Item();
        History.Record(Run(item, Noon, TimeSpan.FromMinutes(2), Note(Rating.Perfect, 0)), Day);
        Library.Delete(item).ShouldBeTrue();
        History.Runs().Single().LibraryItemId.ShouldBeNull();
        History.Sessions().Single().PracticeSeconds.ShouldBe(120);
        History.Record(Run(item, Noon, TimeSpan.FromMinutes(1), Note(Rating.Perfect, 0)), Day).ShouldBeGreaterThan(0); // the item is gone: stored unlinked
        History.Runs().ShouldAllBe(r => r.LibraryItemId == null);
    }

    [Fact]
    public void Clearing_an_item_removes_its_runs_and_bests_and_keeps_the_practice_time()
    {
        var (item, other) = (Item(), Item());
        History.Record(Run(item, Noon, TimeSpan.FromMinutes(2), Note(Rating.Perfect, 0), Note(Rating.Missed, null)), Day);
        History.Record(Run(other, Noon.AddMinutes(5), TimeSpan.FromMinutes(1), Note(Rating.Perfect, 0)), Day);
        Library.RecordCleanTempo(item, 90).ShouldBeTrue();
        Library.RecordCleanTempo(other, 80).ShouldBeTrue();
        Library.RecordPerform(item, Drumpilot.Core.Judging.PerformGrade.A, 0.9).ShouldBeTrue();

        History.ClearItem(item).ShouldBe(1); // #210

        var cleared = Library.Find(item)!;
        (cleared.Practice, cleared.BestCleanBpm, cleared.BestGrade).ShouldBe((null, null, null));
        History.Runs(item).ShouldBeEmpty();
        History.CleanTempos(item).ShouldBeEmpty();
        History.Runs().Single().LibraryItemId.ShouldBe(other); // the other item keeps its history
        History.Hits(History.Runs().Single().Id).Count.ShouldBe(1);
        (Library.Find(other)!.BestCleanBpm, History.CleanTempos(other).Count).ShouldBe((80.0, 1));
        History.Sessions().Single().PracticeSeconds.ShouldBe(180); // you did practise that day
        History.ClearItem(item).ShouldBe(0); // nothing left
    }
}
