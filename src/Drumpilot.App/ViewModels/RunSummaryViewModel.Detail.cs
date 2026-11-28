using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.App.Resources;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.App.ViewModels;

/// <summary>What summary v2 (#58) needs of a run beyond its tally: every judgement with its place in the song, the song and the coloured heads.</summary>
public sealed record RunDetail(IReadOnlyList<Judgement> Judgements, IReadOnlyList<SongPlace> Places, Song Song,
    IReadOnlyDictionary<NoteRef, Judgement> Heads, DynamicsSummary? Dynamics = null);

/// <summary>A tab of the timing histogram: all hits or one instrument group (mockup 04).</summary>
public sealed record HistogramTab(string Label, InstrumentGroup? Group);

/// <summary>A finding of the run (mockup 04 "Insights"): an icon, the words in bold, and the rest of the sentence.</summary>
public sealed record InsightRow(string Icon, string Bold, string Rest, bool IsWarning);

/// <summary>A worst bar (mockup 04): the bar alone with its coloured heads, "Bar 2 · 62 %" and what went wrong.</summary>
/// <param name="Bar">The written bar, 0-based.</param>
public sealed record WorstBarRow(int Bar, string Title, string Detail, Song Song, IReadOnlyDictionary<NoteRef, int> Heads)
{
    /// <summary>#213: the bar's notes missed by a hit too far off (true = too early).</summary>
    public IReadOnlyDictionary<NoteRef, bool> OffTimeHeads { get; init; } = new Dictionary<NoteRef, bool>();
}

/// <summary>A label on the drift chart's time axis: where a loop round starts.</summary>
public sealed record DriftMark(double X, string Label);

public sealed partial class RunSummaryViewModel
{
    public const double DriftHeight = 140;
    private const double DriftAxisWidth = 30;

    /// <summary>The width of the charts: the card's, set by the view (#155); <see cref="HistogramWidth"/> until it is known.</summary>
    public double ChartWidth { get; private set; } = HistogramWidth;

    /// <summary>The drift chart's plot: the chart width less its axis.</summary>
    public double DriftWidth => ChartWidth - DriftAxisWidth;

    /// <summary>The view reports the room for the charts (#155): they are drawn again for it.</summary>
    public void SetChartWidth(double width)
    {
        width = Math.Max(320, Math.Floor(width));
        if (Math.Abs(width - ChartWidth) < 1)
            return;
        ChartWidth = width;
        DrawDrift();
        OnPropertyChanged(string.Empty); // every position depends on it
    }

    private static readonly CompositeFormat WorstBarFormat = CompositeFormat.Parse(Strings.SummaryWorstBarTitle);
    private static readonly CompositeFormat RoundFormat = CompositeFormat.Parse(Strings.SummaryDriftRound);
    private static readonly CompositeFormat DriftFormat = CompositeFormat.Parse(Strings.SummaryDriftChange);
    private static readonly CompositeFormat BeatFormat = CompositeFormat.Parse(Strings.SummaryBeat);
    private static readonly CompositeFormat AndFormat = CompositeFormat.Parse(Strings.SummaryBeatAnd);
    private static readonly CompositeFormat EFormat = CompositeFormat.Parse(Strings.SummaryBeatE);
    private static readonly CompositeFormat AFormat = CompositeFormat.Parse(Strings.SummaryBeatA);
    private static readonly CompositeFormat TripletFormat = CompositeFormat.Parse(Strings.SummaryBeatTriplet);
    private static readonly CompositeFormat RushesFormat = CompositeFormat.Parse(Strings.SummaryInsightRushes);
    private static readonly CompositeFormat DragsFormat = CompositeFormat.Parse(Strings.SummaryInsightDrags);
    private static readonly CompositeFormat ByFormat = CompositeFormat.Parse(Strings.SummaryInsightBy);
    private static readonly CompositeFormat MissedAtFormat = CompositeFormat.Parse(Strings.SummaryInsightMissedAt);
    private static readonly CompositeFormat MissedTimesFormat = CompositeFormat.Parse(Strings.SummaryInsightMissedTimes);
    private static readonly CompositeFormat DriftInsightFormat = CompositeFormat.Parse(Strings.SummaryInsightDrift);
    private static readonly CompositeFormat AccentsWeakFormat = CompositeFormat.Parse(Strings.SummaryInsightAccents);
    private static readonly CompositeFormat GhostsLoudFormat = CompositeFormat.Parse(Strings.SummaryInsightGhosts);
    private static readonly CompositeFormat AccentsSofterFormat = CompositeFormat.Parse(Strings.SummaryInsightAccentsSofter);
    private static readonly CompositeFormat GhostsLouderFormat = CompositeFormat.Parse(Strings.SummaryInsightGhostsLouder);

    private JudgingTally? _run;
    private double _perfectMs;
    private Dictionary<InstrumentGroup, List<double>> _groupOffsets = [];

    /// <summary>All hits, then each instrument group with hits.</summary>
    public IReadOnlyList<HistogramTab> HistogramTabs { get; private set; } = [];

    public bool HasHistogramTabs => HistogramTabs.Count > 2;

    [ObservableProperty]
    private HistogramTab? _selectedTab;

    partial void OnSelectedTabChanged(HistogramTab? value)
    {
        if (_run is null)
            return;
        var offsets = value?.Group is { } group ? _groupOffsets.GetValueOrDefault(group) ?? [] : _run.AllOffsets.ToList();
        Bars = Histogram(offsets, _perfectMs);
        HasMean = offsets.Count > 0;
        var mean = offsets.Count > 0 ? offsets.Average() : 0;
        _meanMs = mean;
        OnPropertyChanged(nameof(MeanX));
        MeanLabel = offsets.Count > 0 ? string.Format(CultureInfo.CurrentCulture, MeanFormat, LiveFeedbackViewModel.Ms(mean)) : "";
    }

    private IReadOnlyList<DriftPoint> _drift = [];

    // The drift line and its round marks for the chart width.
    private void DrawDrift()
    {
        if (_drift is not { Count: >= 2 } drift)
            return;
        double Px(int index) => index * DriftWidth / (drift.Count - 1);
        double Py(double ms) => DriftHeight / 2 - Math.Clamp(ms, -DriftRangeMs, DriftRangeMs) / DriftRangeMs * (DriftHeight / 2);
        DriftPath = "M" + string.Join(" L", drift.Select(p => Px(p.Index).ToString("0.#", CultureInfo.InvariantCulture) + ","
            + Py(p.MeanMs).ToString("0.#", CultureInfo.InvariantCulture)));
        DriftMarks = drift.Where(p => p.Index > 0 && p.Round != drift[p.Index - 1].Round)
            .Select(p => new DriftMark(Px(p.Index), string.Format(CultureInfo.CurrentCulture, RoundFormat, p.Round + 1))).ToList();
    }

    /// <summary>The drift chart (#58, "offset over the run"): the mean offset per played bar as a line, ±<see cref="DriftRangeMs"/>.</summary>
    public string DriftPath { get; private set; } = "";

    public bool HasDrift => DriftPath.Length > 0;
    public double DriftRangeMs { get; private set; } = 30;
    public string DriftTopLabel => "+" + DriftRangeMs.ToString(CultureInfo.CurrentCulture);
    public string DriftBottomLabel => "−" + DriftRangeMs.ToString(CultureInfo.CurrentCulture);
    public IReadOnlyList<DriftMark> DriftMarks { get; private set; } = [];

    /// <summary>"Drifting early: −9 ms from start to end", "Steady over the run" or empty without enough bars.</summary>
    public string DriftText { get; private set; } = "";

    public IReadOnlyList<InsightRow> Insights { get; private set; } = [];
    public bool HasInsights => Insights.Count > 0;

    public IReadOnlyList<WorstBarRow> WorstBars { get; private set; } = [];
    public bool HasWorstBars => WorstBars.Count > 0;

    /// <summary>Fills summary v2 (#58) from the run's judgements: histogram tabs, the drift, the insights and the worst bars.</summary>
    public RunSummaryViewModel WithDetail(RunDetail detail)
    {
        var culture = CultureInfo.CurrentCulture;
        _groupOffsets = detail.Judgements.Where(j => j.IsHit && j.OffsetMs is not null && j.Note is not null)
            .GroupBy(j => j.Note!.Instrument.Group()).ToDictionary(g => g.Key, g => g.Select(j => j.OffsetMs!.Value).ToList());
        HistogramTabs = [new HistogramTab(Strings.SummaryAll, null), .. _groupOffsets.Keys.Order().Select(g => new HistogramTab(GroupName(g), g))];

        // Offset over the run: one point per played bar, a mark where a loop round starts.
        var drift = RunAnalysis.Drift(detail.Judgements);
        if (drift.Count >= 2)
        {
            DriftRangeMs = Math.Max(30, Math.Ceiling(drift.Max(p => Math.Abs(p.MeanMs)) / 10) * 10);
            _drift = drift;
            DrawDrift();
            var change = RunAnalysis.DriftChange(drift);
            DriftText = change is { } c && Math.Abs(c) >= RunAnalysis.NotableDriftMs
                ? string.Format(culture, DriftFormat, c < 0 ? Strings.SummaryDriftEarly : Strings.SummaryDriftLate, LiveFeedbackViewModel.Ms(c))
                : change is null ? "" : Strings.SummaryDriftSteady;
        }

        // Insights: timing and misses per position, the drift, then the dynamics.
        var rows = RunAnalysis.Insights(detail.Judgements, detail.Song).Select(Word).ToList();
        if (detail.Dynamics?.AccentContrast is { } accent && accent < DynamicsSettings.Default.AccentContrast / 2)
            rows.Add(new InsightRow("≈", Strings.SummaryInsightAccentsBold,
                string.Format(culture, Math.Round(100 * accent) < 0 ? AccentsSofterFormat : AccentsWeakFormat, Size(accent), Size(DynamicsSettings.Default.AccentContrast)), true));
        if (detail.Dynamics?.GhostContrast is { } ghost && ghost > -DynamicsSettings.Default.GhostContrast / 2)
            rows.Add(new InsightRow("≈", Strings.SummaryInsightGhostsBold,
                string.Format(culture, Math.Round(100 * ghost) > 0 ? GhostsLouderFormat : GhostsLoudFormat, Size(ghost), Size(DynamicsSettings.Default.GhostContrast)), true));
        Insights = rows.Take(4).ToList();

        // Worst bars: the bar alone, its heads coloured as they were judged last.
        var bars = detail.Places.Select(p => p.Bar).ToList();
        WorstBars = RunAnalysis.WorstBars(detail.Judgements, bars).Select(b =>
        {
            var song = SongExcerpt.Of(detail.Song, b.Bar, b.Bar, detail.Song.Metadata.Title) with { Sections = [] };
            var judged = detail.Heads.Where(h => h.Key.MeasureIndex == b.Bar && h.Value.IsNoteRating)
                .Select(h => KeyValuePair.Create(new NoteRef(0, h.Key.Note), h.Value)).ToList();
            var heads = judged.ToDictionary(h => h.Key, h => (int)h.Value.Rating);
            var parts = new List<string>();
            if (b.Missed > 0)
                parts.Add(b.Missed.ToString(culture) + " " + Strings.PlayMissed.ToLower(culture));
            if (b.Early > 0)
                parts.Add(b.Early.ToString(culture) + " " + Strings.PlayEarly.ToLower(culture));
            if (b.Late > 0)
                parts.Add(b.Late.ToString(culture) + " " + Strings.PlayLate.ToLower(culture));
            if (b.Wrong > 0)
                parts.Add(b.Wrong.ToString(culture) + " " + Strings.PlayWrong.ToLower(culture));
            return new WorstBarRow(b.Bar, string.Format(culture, WorstBarFormat, b.Bar + 1, Percent(b.Score)), string.Join(" · ", parts), song, heads)
            {
                OffTimeHeads = ViewModels.OffTimeHeads.Of(judged),
            };
        }).ToList();

        SelectedTab = HistogramTabs[0];
        return this;
    }

    // "Snare rushes on beat 4" by 15 ms on average; "Kick on the “and” of 3" was missed 9×; "Drifting early": −9 ms from start to end.
    private static InsightRow Word(Insight insight)
    {
        var culture = CultureInfo.CurrentCulture;
        var group = insight.Group is { } g ? GroupName(g) : "";
        var where = insight.Position is { } p ? Position(p) : "";
        return insight.Kind switch
        {
            InsightKind.Timing => new InsightRow(insight.Value < 0 ? "«" : "»",
                string.Format(culture, insight.Value < 0 ? RushesFormat : DragsFormat, group, where),
                string.Format(culture, ByFormat, Math.Round(Math.Abs(insight.Value)).ToString(culture)), false),
            InsightKind.Missed => new InsightRow("✕", string.Format(culture, MissedAtFormat, group, where),
                string.Format(culture, MissedTimesFormat, insight.Count), true),
            _ => new InsightRow("↗", insight.Value < 0 ? Strings.SummaryDriftEarly : Strings.SummaryDriftLate,
                string.Format(culture, DriftInsightFormat, LiveFeedbackViewModel.Ms(insight.Value)), false),
        };
    }

    /// <summary>"beat 4", "the “and” of 3", "the “e” of 2", "the “a” of 1", "the 2nd triplet of 3".</summary>
    internal static string Position(BeatPosition p)
    {
        var culture = CultureInfo.CurrentCulture;
        bool Is(double fraction) => Math.Abs(p.Fraction - fraction) < 0.01;
        return Is(0) ? string.Format(culture, BeatFormat, p.Beat)
            : Is(0.5) ? string.Format(culture, AndFormat, p.Beat)
            : Is(0.25) ? string.Format(culture, EFormat, p.Beat)
            : Is(0.75) ? string.Format(culture, AFormat, p.Beat)
            : Is(1.0 / 3) ? string.Format(culture, TripletFormat, 2, p.Beat)
            : Is(2.0 / 3) ? string.Format(culture, TripletFormat, 3, p.Beat)
            : string.Format(culture, BeatFormat, p.Beat);
    }
}
