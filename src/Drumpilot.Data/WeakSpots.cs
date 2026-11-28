using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>How one instrument went (#70): its notes and how they were played.</summary>
/// <param name="PerfectShare">Perfect notes out of all notes (0–1).</param>
/// <param name="MeanOffsetMs">Mean timing of the hit notes (negative = early, rushing).</param>
public sealed record InstrumentSpot(DrumInstrument Instrument, int Notes, double PerfectShare, int Early, int Late, int Missed, int Wrong,
    double? MeanOffsetMs)
{
    /// <summary>"rushes", "drags" or "on time": a mean offset of 8 ms or more is a tendency (docs/judging.md).</summary>
    public string Tendency => MeanOffsetMs switch
    {
        <= -WeakSpots.TendencyMs => "rushes",
        >= WeakSpots.TendencyMs => "drags",
        _ => "on time",
    };
}

/// <summary>An instrument in a tempo band (#70: "my snare rushes at fast tempos").</summary>
public sealed record TempoSpot(string Band, DrumInstrument Instrument, int Notes, double PerfectShare, double? MeanOffsetMs);

/// <summary>Where the player loses notes (#70, the practice coach): per instrument, and per instrument and tempo band.</summary>
public sealed record WeakSpotReport(int Runs, int Notes, IReadOnlyList<InstrumentSpot> Instruments, IReadOnlyList<TempoSpot> ByTempo);

/// <summary>
/// Reads the stored hits of a time span (#57) for the coach (#70): per instrument the share of Perfect notes, early, late, missed and
/// wrong, and the mean timing; and the same per tempo band, so a tendency that only shows at fast tempi is found.
/// </summary>
public static class WeakSpots
{
    public const double TendencyMs = 8;

    /// <summary>A band needs this many notes of an instrument to say something.</summary>
    public const int MinNotesPerBand = 20;

    private static readonly (string Name, int From)[] Bands = [("under 80 BPM", 0), ("80–99 BPM", 80), ("100–119 BPM", 100), ("120–139 BPM", 120), ("140 BPM and up", 140)];

    private static string BandOf(int bpm) => Bands.Last(b => bpm >= b.From).Name;

    /// <summary>The report of the runs that ended since <paramref name="since"/>, from a database (also a read-only one).</summary>
    public static WeakSpotReport Since(string databasePath, DateTimeOffset since)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var runs = db.Runs.AsNoTracking().Where(r => r.EndedAt >= since).Select(r => new { r.Id, r.Bpm }).ToDictionary(r => r.Id, r => r.Bpm);
        var ids = runs.Keys.ToList();
        var hits = db.Hits.AsNoTracking().Where(h => ids.Contains(h.RunId))
            .Select(h => new { h.RunId, h.Rating, h.Expected, h.Played, h.OffsetMs }).AsEnumerable()
            .Select(h => (runs[h.RunId], h.Rating, h.Expected, h.Played, h.OffsetMs)).ToList();
        return From(runs.Count, hits);
    }

    /// <summary>The report from hits: (tempo of the run, rating, notated instrument, played pad, offset).</summary>
    public static WeakSpotReport From(int runs, IReadOnlyList<(int Bpm, Rating Rating, DrumInstrument? Expected, DrumInstrument? Played, double? OffsetMs)> hits)
    {
        var notes = hits.Where(h => h.Expected is not null && h.Rating is Rating.Perfect or Rating.Early or Rating.Late or Rating.Missed).ToList();
        var wrong = hits.Where(h => h.Rating == Rating.Wrong && h.Played is not null).GroupBy(h => h.Played!.Value).ToDictionary(g => g.Key, g => g.Count());
        static double? Mean(IEnumerable<double?> offsets) => offsets.OfType<double>().ToList() is { Count: > 0 } list ? Math.Round(list.Average(), 1) + 0.0 : null; // + 0.0: no "-0"
        static double Share(int part, int all) => all == 0 ? 0 : Math.Round((double)part / all, 3);

        var instruments = notes.GroupBy(h => h.Expected!.Value).Select(g => new InstrumentSpot(g.Key, g.Count(),
                Share(g.Count(h => h.Rating == Rating.Perfect), g.Count()), g.Count(h => h.Rating == Rating.Early), g.Count(h => h.Rating == Rating.Late),
                g.Count(h => h.Rating == Rating.Missed), wrong.GetValueOrDefault(g.Key), Mean(g.Where(h => h.Rating != Rating.Missed).Select(h => h.OffsetMs))))
            .OrderBy(s => s.PerfectShare).ThenByDescending(s => s.Notes).ToList();
        var byTempo = notes.GroupBy(h => (Band: BandOf(h.Bpm), Instrument: h.Expected!.Value)).Where(g => g.Count() >= MinNotesPerBand)
            .Select(g => new TempoSpot(g.Key.Band, g.Key.Instrument, g.Count(), Share(g.Count(h => h.Rating == Rating.Perfect), g.Count()),
                Mean(g.Where(h => h.Rating != Rating.Missed).Select(h => h.OffsetMs))))
            .OrderBy(s => s.Instrument).ThenBy(s => Array.FindIndex(Bands, b => b.Name == s.Band)).ToList();
        return new WeakSpotReport(runs, notes.Count, instruments, byTempo);
    }
}
