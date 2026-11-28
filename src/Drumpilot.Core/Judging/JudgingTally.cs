using Drumpilot.Core.Music;

namespace Drumpilot.Core.Judging;

/// <summary>Mean offset (negative = rushing) and standard deviation of the hits of one instrument group, in ms.</summary>
public sealed record OffsetStats(int Count, double MeanMs, double StandardDeviationMs);

/// <summary>The notes of one instrument group in a run: how many there were, how many were hit, and the offsets of the hits.</summary>
public sealed record GroupTally(InstrumentGroup Group, int Notes, int Hits, OffsetStats? Offsets)
{
    public double Accuracy => Notes == 0 ? 0 : (double)Hits / Notes;
}

/// <summary>
/// Counts of a run and the numbers of docs/judging.md#accuracy-and-score-summary: accuracy, timing score, mean offset and spread
/// overall and per instrument group (for the counter bar #29 and the session summary #30).
/// </summary>
public sealed class JudgingTally
{
    private readonly int[] _counts = new int[Enum.GetValues<Rating>().Length];
    private readonly Dictionary<InstrumentGroup, List<double>> _offsets = [];
    private readonly Dictionary<InstrumentGroup, (int Notes, int Hits)> _groups = [];

    public int this[Rating rating] => _counts[(int)rating];

    public int Perfect => this[Rating.Perfect];
    public int Early => this[Rating.Early];
    public int Late => this[Rating.Late];
    public int Missed => this[Rating.Missed];
    public int Wrong => this[Rating.Wrong];

    /// <summary>Hi-hat notes hit open where they are closed or the other way round, counted anyway (lenient judging, #48): the warning of the
    /// summary. Under strict judging such hits are Wrong instead.</summary>
    public int HiHatOpenClosed { get; private set; }

    /// <summary>The outcomes of the ornaments (flam, drag, buzz, #50): a separate score dimension.</summary>
    public IReadOnlyList<OrnamentOutcome> Ornaments => _ornaments;

    private readonly List<OrnamentOutcome> _ornaments = [];

    /// <summary>The ornaments played as notated, 0–100; null without ornaments.</summary>
    public double? OrnamentScore => Ornaments.Count == 0 ? null : 100.0 * Ornaments.Count(o => o.IsCorrect) / Ornaments.Count;

    /// <summary>Notes decided so far (every note ends as Perfect, Early, Late or Missed).</summary>
    public int Notes => Perfect + Early + Late + Missed;

    /// <summary>Hits played: those that took a note plus the wrong ones.</summary>
    public int Played => Perfect + Early + Late + Wrong;

    /// <summary>(Perfect + Early + Late) / notes, 0–1; null before the first note.</summary>
    public double? Accuracy => Notes == 0 ? null : (double)(Perfect + Early + Late) / Notes;

    /// <summary>The pass rule of a run (docs/judging.md): no note missed and the accuracy at least <paramref name="minAccuracy"/>.</summary>
    public bool IsClean(double minAccuracy = 0.9) => Notes > 0 && Missed == 0 && Accuracy >= minAccuracy;

    /// <summary>Share of the notes rated Perfect, 0–1; null before the first note.</summary>
    public double? PerfectShare => Notes == 0 ? null : (double)Perfect / Notes;

    /// <summary>The default <see cref="IsCleanRound"/> share of Perfect notes (#131).</summary>
    public const double CleanRoundPerfectShare = 0.8;

    /// <summary>
    /// A clean loop round (docs/judging.md#clean-loop-round, #131), what the tempo trainer counts: no note missed, no wrong hit, and
    /// at least <paramref name="minPerfectShare"/> of the notes Perfect.
    /// </summary>
    public bool IsCleanRound(double minPerfectShare = CleanRoundPerfectShare) =>
        Notes > 0 && Missed == 0 && Wrong == 0 && PerfectShare >= minPerfectShare - 1e-9;

    /// <summary>(Perfect × 100 + (Early + Late) × 50 − Wrong × 25) / notes, not below 0; null before the first note. A wrong hit costs a
    /// quarter of a Perfect note, so the penalty weighs the same in a short exercise and a long song (#30).</summary>
    public double? Score => Notes == 0 ? null : Math.Max(0, (Perfect * 100.0 + (Early + Late) * 50.0 - Wrong * 25.0) / Notes);

    /// <summary>Offsets of the Perfect / Early / Late hits.</summary>
    public OffsetStats? Offsets => Stats(_offsets.Values.SelectMany(o => o).ToList());

    public IReadOnlyDictionary<InstrumentGroup, OffsetStats> OffsetsByGroup =>
        _offsets.Where(o => o.Value.Count > 0).ToDictionary(o => o.Key, o => Stats(o.Value)!);

    /// <summary>Every offset of the Perfect / Early / Late hits (for the timing histogram).</summary>
    public IReadOnlyList<double> AllOffsets => _offsets.Values.SelectMany(o => o).ToList();

    /// <summary>Notes, hits and offsets per instrument group, in the order of <see cref="InstrumentGroup"/>.</summary>
    public IReadOnlyList<GroupTally> Groups => _groups.OrderBy(g => g.Key)
        .Select(g => new GroupTally(g.Key, g.Value.Notes, g.Value.Hits, _offsets.TryGetValue(g.Key, out var o) ? Stats(o) : null)).ToList();

    public void Add(Judgement judgement)
    {
        _counts[(int)judgement.Rating]++;
        if (judgement is { IsHit: true, Reason: JudgementReason.HiHatOpenClosed })
            HiHatOpenClosed++;
        if (judgement.Ornament is { } ornament)
        {
            _ornaments.Add(ornament);
            return;
        }
        if (judgement.Rating == Rating.Stroke)
            return; // part of its ornament note, not a note of its own
        if (judgement.Note is { } judged)
        {
            var (notes, hits) = _groups.GetValueOrDefault(judged.Instrument.Group());
            _groups[judged.Instrument.Group()] = (notes + 1, hits + (judgement.IsHit ? 1 : 0));
        }
        if (judgement is { IsHit: true, OffsetMs: { } offset, Note: { } note })
        {
            var group = note.Instrument.Group();
            if (!_offsets.TryGetValue(group, out var list))
                _offsets[group] = list = [];
            list.Add(offset);
        }
    }

    public void AddRange(IEnumerable<Judgement> judgements)
    {
        foreach (var judgement in judgements)
            Add(judgement);
    }

    private static OffsetStats? Stats(List<double> offsets)
    {
        if (offsets.Count == 0)
            return null;
        var mean = offsets.Average();
        var variance = offsets.Count > 1 ? offsets.Sum(o => (o - mean) * (o - mean)) / (offsets.Count - 1) : 0;
        return new OffsetStats(offsets.Count, mean, Math.Sqrt(variance));
    }
}
