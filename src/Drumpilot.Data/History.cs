using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Drumpilot.Data;

/// <summary>How a run was played (#57).</summary>
public enum RunMode
{
    Practice,
    Perform,

    /// <summary>Practice in wait mode (#43): the cursor waits for the right hit, so timing does not count.</summary>
    Wait,
}

/// <summary>A practice day (#57, table <c>Sessions</c>): the calendar day (local time) and the time played on it.</summary>
public sealed class PracticeSession
{
    public int Id { get; set; }
    public int ProfileId { get; set; } = 1;
    public DateOnly Day { get; set; }

    /// <summary>The sum of the day's run durations.</summary>
    public double PracticeSeconds { get; set; }
}

/// <summary>One run (#57, table <c>Runs</c>): play → stop, or a loop until stopped, with its summary metrics.</summary>
public sealed class PracticeRun
{
    public int Id { get; set; }
    public int SessionId { get; set; }

    /// <summary>The library item played; null for a song that is not stored (import preview) or an item deleted since.</summary>
    public int? LibraryItemId { get; set; }

    public required string Title { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public RunMode Mode { get; set; }
    public int Bpm { get; set; }

    /// <summary>The difficulty preset ("Normal", "Pro", "Custom").</summary>
    public required string Difficulty { get; set; }

    public Strictness Strictness { get; set; }

    /// <summary>The written bar (0-based) the run started at.</summary>
    public int FromBar { get; set; }

    /// <summary>Played to the end (not stopped by the player).</summary>
    public bool Completed { get; set; }

    /// <summary>The settings of the run as JSON: timing windows, loop, wait mode, tempo trainer, metronome.</summary>
    public required string Settings { get; set; }

    public int Notes { get; set; }
    public int Perfect { get; set; }
    public int Early { get; set; }
    public int Late { get; set; }
    public int Missed { get; set; }
    public int Wrong { get; set; }
    public double? Accuracy { get; set; }
    public double? Score { get; set; }
    public double? MeanOffsetMs { get; set; }
    public double? SpreadMs { get; set; }

    /// <summary>The Perform grade (#40) and its overall score; null for practice.</summary>
    public PerformGrade? Grade { get; set; }

    public double? Overall { get; set; }
}

/// <summary>One judged note or wrong hit of a run (#57, table <c>Hits</c>).</summary>
public sealed class RunHit
{
    public long Id { get; set; }
    public int RunId { get; set; }
    public Rating Rating { get; set; }
    public JudgementReason Reason { get; set; }

    /// <summary>Where it was in the song: the note's tick, or the wrong hit's.</summary>
    public double? Tick { get; set; }

    /// <summary>The written bar (0-based), for the worst bars (#58).</summary>
    public int? Bar { get; set; }

    /// <summary>The notated instrument; null for a wrong hit.</summary>
    public DrumInstrument? Expected { get; set; }

    /// <summary>The pad hit (as mapped); null when the note was not played or the pad is not mapped.</summary>
    public DrumInstrument? Played { get; set; }

    public Zone Zone { get; set; }
    public int? MidiNote { get; set; }
    public int? Velocity { get; set; }

    /// <summary>A hi-hat hit: open (pedal up, or an open note) or closed.</summary>
    public bool? HiHatOpen { get; set; }

    /// <summary>The hit's song time in ms at the practice tempo.</summary>
    public double? TimeMs { get; set; }

    /// <summary>Hit − note in ms (negative = early).</summary>
    public double? OffsetMs { get; set; }
}

/// <summary>A run to store (#57): what the play view knows at its end.</summary>
public sealed record RunRecord(int? ItemId, string Title, DateTimeOffset StartedAt, DateTimeOffset EndedAt, RunMode Mode, int Bpm, string Difficulty,
    Strictness Strictness, int FromBar, bool Completed, string Settings, RunMetrics Metrics, IReadOnlyList<HitRecord> Hits)
{
    public PerformGrade? Grade { get; init; }
    public double? Overall { get; init; }
}

/// <summary>The summary numbers of a run (docs/judging.md#accuracy-and-score-summary).</summary>
public sealed record RunMetrics(int Notes, int Perfect, int Early, int Late, int Missed, int Wrong, double? Accuracy, double? Score,
    double? MeanOffsetMs, double? SpreadMs)
{
    public static RunMetrics From(JudgingTally tally) => new(tally.Notes, tally.Perfect, tally.Early, tally.Late, tally.Missed, tally.Wrong,
        tally.Accuracy, tally.Score, tally.Offsets?.MeanMs, tally.Offsets?.StandardDeviationMs);
}

/// <summary>A judged note or wrong hit of a run to store.</summary>
public sealed record HitRecord(Rating Rating, JudgementReason Reason, double? Tick, int? Bar, DrumInstrument? Expected, DrumInstrument? Played,
    Zone Zone, int? MidiNote, int? Velocity, bool? HiHatOpen, double? TimeMs, double? OffsetMs);

/// <summary>What the history says about a library item (#57): for the library's columns and tiles.</summary>
public sealed record ItemPractice(int Runs, int Days, DateTimeOffset LastPractisedAt, double? LastAccuracy, string? LastDifficulty = null);

/// <summary>Sessions, runs and hits (#57). Each call opens its own short-lived context.</summary>
public sealed class HistoryRepository(string databasePath)
{
    /// <summary>
    /// Clears the practice history of a library item (#210): its runs with their hits, its clean tempos and its bests (best clean tempo,
    /// best grade: its course progress starts again). The days keep their practice time (you did practise then); the item, its goal,
    /// pass rule, tags and mix stay. Returns how many runs went.
    /// </summary>
    public int ClearItem(int itemId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        using var transaction = db.Database.BeginTransaction();
        db.Hits.Where(h => db.Runs.Any(r => r.Id == h.RunId && r.LibraryItemId == itemId)).ExecuteDelete();
        var runs = db.Runs.Where(r => r.LibraryItemId == itemId).ExecuteDelete();
        db.CleanTempos.Where(c => c.LibraryItemId == itemId).ExecuteDelete();
        db.LibraryItems.Where(i => i.Id == itemId).ExecuteUpdate(s => s
            .SetProperty(i => i.BestCleanBpm, (double?)null).SetProperty(i => i.BestCleanAt, (DateTimeOffset?)null)
            .SetProperty(i => i.BestGrade, (PerformGrade?)null).SetProperty(i => i.BestGradeScore, (double?)null)
            .SetProperty(i => i.BestGradeAt, (DateTimeOffset?)null));
        transaction.Commit();
        return runs;
    }

    /// <summary>Stores a run with its hits on the practice day of its end (local time) and adds its duration to the day.</summary>
    public int Record(RunRecord run, DateOnly day)
    {
        using var db = DrumpilotDb.Open(databasePath);
        using var transaction = db.Database.BeginTransaction();
        var session = db.Sessions.FirstOrDefault(s => s.ProfileId == 1 && s.Day == day);
        if (session is null)
        {
            session = new PracticeSession { Day = day };
            db.Sessions.Add(session);
        }
        session.PracticeSeconds += Math.Max(0, (run.EndedAt - run.StartedAt).TotalSeconds);
        db.SaveChanges();

        var tally = run.Metrics;
        var stored = new PracticeRun
        {
            SessionId = session.Id,
            LibraryItemId = run.ItemId is { } id && db.LibraryItems.Any(i => i.Id == id) ? id : null,
            Title = run.Title,
            StartedAt = run.StartedAt,
            EndedAt = run.EndedAt,
            Mode = run.Mode,
            Bpm = run.Bpm,
            Difficulty = run.Difficulty,
            Strictness = run.Strictness,
            FromBar = run.FromBar,
            Completed = run.Completed,
            Settings = run.Settings,
            Notes = tally.Notes,
            Perfect = tally.Perfect,
            Early = tally.Early,
            Late = tally.Late,
            Missed = tally.Missed,
            Wrong = tally.Wrong,
            Accuracy = tally.Accuracy,
            Score = tally.Score,
            MeanOffsetMs = tally.MeanOffsetMs,
            SpreadMs = tally.SpreadMs,
            Grade = run.Grade,
            Overall = run.Overall,
        };
        db.Runs.Add(stored);
        db.SaveChanges();
        InsertHits(db, stored.Id, run.Hits);
        transaction.Commit();
        return stored.Id;
    }

    // #227: the hits (a song has some 1700) through one prepared statement. EF tracked an entry per row through SaveChanges, megabytes
    // that survived the collections meanwhile: their pauses stopped the audio thread while the kit's last cymbal still rang.
    private static void InsertHits(DrumpilotDb db, int runId, IReadOnlyList<HitRecord> hits)
    {
        using var insert = db.Database.GetDbConnection().CreateCommand();
        insert.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        insert.CommandText = "INSERT INTO Hits (RunId, Rating, Reason, Tick, Bar, Expected, Played, Zone, MidiNote, Velocity, HiHatOpen, TimeMs, OffsetMs) " +
            "VALUES ($run, $rating, $reason, $tick, $bar, $expected, $played, $zone, $midi, $velocity, $open, $time, $offset)";
        System.Data.Common.DbParameter Parameter(string name)
        {
            var parameter = insert.CreateParameter();
            parameter.ParameterName = name;
            insert.Parameters.Add(parameter);
            return parameter;
        }
        var (run, rating, reason, tick, bar, expected, played, zone, midi, velocity, open, time, offset) = (Parameter("$run"), Parameter("$rating"),
            Parameter("$reason"), Parameter("$tick"), Parameter("$bar"), Parameter("$expected"), Parameter("$played"), Parameter("$zone"),
            Parameter("$midi"), Parameter("$velocity"), Parameter("$open"), Parameter("$time"), Parameter("$offset"));
        run.Value = runId;
        insert.Prepare();
        foreach (var h in hits)
        {
            // Enums as their names, as the model maps them (HasConversion<string>).
            rating.Value = h.Rating.ToString();
            reason.Value = h.Reason.ToString();
            tick.Value = (object?)h.Tick ?? DBNull.Value;
            bar.Value = (object?)h.Bar ?? DBNull.Value;
            expected.Value = (object?)h.Expected?.ToString() ?? DBNull.Value;
            played.Value = (object?)h.Played?.ToString() ?? DBNull.Value;
            zone.Value = h.Zone.ToString();
            midi.Value = (object?)h.MidiNote ?? DBNull.Value;
            velocity.Value = (object?)h.Velocity ?? DBNull.Value;
            open.Value = (object?)h.HiHatOpen ?? DBNull.Value;
            time.Value = (object?)h.TimeMs ?? DBNull.Value;
            offset.Value = (object?)h.OffsetMs ?? DBNull.Value;
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>Per library item: runs, practice days, when it was last practised and the accuracy of that run and its difficulty (#149).</summary>
    public IReadOnlyDictionary<int, ItemPractice> ItemPractice()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return ItemPractice(db);
    }

    internal static IReadOnlyDictionary<int, ItemPractice> ItemPractice(DrumpilotDb db)
    {
        var runs = db.Runs.AsNoTracking().Where(r => r.LibraryItemId != null)
            .Select(r => new { Item = r.LibraryItemId!.Value, r.SessionId, r.EndedAt, r.Accuracy, r.Difficulty, r.Id }).ToList();
        return runs.GroupBy(r => r.Item).ToDictionary(g => g.Key, g =>
        {
            var last = g.MaxBy(r => (r.EndedAt, r.Id))!;
            return new ItemPractice(g.Count(), g.Select(r => r.SessionId).Distinct().Count(), last.EndedAt, last.Accuracy, last.Difficulty);
        });
    }

    /// <summary>The runs of an item (or all), oldest first.</summary>
    public IReadOnlyList<PracticeRun> Runs(int? itemId = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var runs = db.Runs.AsNoTracking();
        if (itemId is { } id)
            runs = runs.Where(r => r.LibraryItemId == id);
        return runs.OrderBy(r => r.EndedAt).ThenBy(r => r.Id).ToList();
    }

    /// <summary>The judged notes and wrong hits of a run, in the order they were stored.</summary>
    public IReadOnlyList<RunHit> Hits(int runId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.Hits.AsNoTracking().Where(h => h.RunId == runId).OrderBy(h => h.Id).ToList();
    }

    /// <summary>The best clean tempo of an item (or all items) each time it rose, oldest first (#60).</summary>
    public IReadOnlyList<CleanTempo> CleanTempos(int? itemId = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var rows = db.CleanTempos.AsNoTracking();
        if (itemId is { } id)
            rows = rows.Where(c => c.LibraryItemId == id);
        return rows.OrderBy(c => c.At).ThenBy(c => c.Id).ToList();
    }

    /// <summary>The mean offset of an instrument group's hits since a moment (#61: timing goals) and how many hits; null without hits.</summary>
    public (double MeanMs, int Hits)? GroupOffset(InstrumentGroup group, DateTimeOffset since)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var runs = db.Runs.AsNoTracking().Where(r => r.EndedAt >= since).Select(r => r.Id);
        var offsets = db.Hits.AsNoTracking()
            .Where(h => runs.Contains(h.RunId) && h.OffsetMs != null && h.Expected != null
                        && (h.Rating == Rating.Perfect || h.Rating == Rating.Early || h.Rating == Rating.Late))
            .Select(h => new { h.Expected, h.OffsetMs }).AsEnumerable()
            .Where(h => h.Expected!.Value.Group() == group).Select(h => h.OffsetMs!.Value).ToList();
        return offsets.Count == 0 ? null : (offsets.Average(), offsets.Count);
    }

    /// <summary>The practice days, oldest first.</summary>
    public IReadOnlyList<PracticeSession> Sessions()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.Sessions.AsNoTracking().Where(s => s.ProfileId == 1).OrderBy(s => s.Day).ToList();
    }
}

/// <summary>A new best clean tempo of a library item (#60, table <c>CleanTempos</c>): the best clean tempo over time.</summary>
public sealed class CleanTempo
{
    public int Id { get; set; }
    public int LibraryItemId { get; set; }
    public double Bpm { get; set; }
    public DateTimeOffset At { get; set; }
}
