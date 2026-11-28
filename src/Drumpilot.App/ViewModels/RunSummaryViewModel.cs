using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.App.ViewModels;

/// <summary>One bar of the timing histogram: its height in px and which window its centre lies in.</summary>
public sealed record HistogramBar(double Height, bool IsPerfect, bool IsEarly, bool IsLate);

/// <summary>A row of the per-instrument table.</summary>
/// <param name="VelocityText">"even" / "uneven" for the velocities of the group's normal hits (#49, mockup 04), "—" without enough of them.</param>
public sealed record GroupRow(string Name, string AccuracyText, double BarWidth, bool IsWeak, string MeanText, bool IsRushing, string SpreadText,
    string VelocityText = "—", bool IsUneven = false);

/// <summary>The pass rule card of the run summary (#53, mockup 04): "Pass rule at 80 BPM", the rule, "2 / 3 clean runs" and how far.</summary>
public sealed record PassCard(string Title, string Detail, string Progress, double Share, bool Reached);

/// <summary>All runs of today on one item ("today on this item", #30 refinement).</summary>
public sealed class DayTally
{
    public JudgingTally Total { get; } = new();
    public int Runs { get; set; }
    public double? BestAccuracy { get; set; }
}

/// <summary>
/// The run summary (#30, mockup 04): shown when a run (one play → stop) with at least one hit ends. Accuracy, timing score,
/// counts, mean offset and spread, a timing histogram, the instrument groups and today's runs on the item; dynamics (#49); with
/// summary v2 (#58, <see cref="WithDetail"/>) the histogram per instrument group, the offset over the run, insights and the worst bars.
/// </summary>
public sealed partial class RunSummaryViewModel : ObservableObject
{
    public const double HistogramRangeMs = 60;
    public const double HistogramBinMs = 5;
    public const double HistogramWidth = 480;
    public const double HistogramHeight = 170;

    /// <summary>A group's mean offset from this much rushing on is highlighted (the snare that rushes, mockup 04).</summary>
    public const double NotableMs = 10;

    private static readonly CompositeFormat SubtitleFormat = CompositeFormat.Parse(Strings.SummarySubtitle);
    private static readonly CompositeFormat TodayFormat = CompositeFormat.Parse(Strings.SummaryToday);
    private static readonly CompositeFormat DynamicsTipFormat = CompositeFormat.Parse(Strings.SummaryDynamicsTip);
    private static readonly CompositeFormat AccentsFormat = CompositeFormat.Parse(Strings.SummaryAccents);
    private static readonly CompositeFormat GhostsFormat = CompositeFormat.Parse(Strings.SummaryGhosts);
    private static readonly CompositeFormat OrnamentsFormat = CompositeFormat.Parse(Strings.SummaryOrnaments);
    private static readonly CompositeFormat PerformOverallFormat = CompositeFormat.Parse(Strings.PerformOverall);
    private static readonly CompositeFormat PerformTimingFormat = CompositeFormat.Parse(Strings.PerformTiming);
    private static readonly CompositeFormat PerformDynamicsFormat = CompositeFormat.Parse(Strings.PerformDynamics);
    private static readonly CompositeFormat PerformConsistencyFormat = CompositeFormat.Parse(Strings.PerformConsistency);
    private static readonly CompositeFormat PerformOrnamentsFormat = CompositeFormat.Parse(Strings.PerformOrnaments);
    private static readonly CompositeFormat LoopsFormat = CompositeFormat.Parse(Strings.SummaryLoops);
    private static readonly CompositeFormat HiHatFormat = CompositeFormat.Parse(Strings.SummaryHiHatOpenClosed);
    private static readonly CompositeFormat MeanFormat = CompositeFormat.Parse(Strings.SummaryMean);
    private static readonly CompositeFormat WorstBarsHintFormat = CompositeFormat.Parse(Strings.SummaryWorstBarsHint);
    private static readonly CompositeFormat PractiseBarFormat = CompositeFormat.Parse(Strings.SummaryPractiseBar);
    private static readonly CompositeFormat AccuracyLabelFormat = CompositeFormat.Parse(Strings.SummaryAccuracyAt);

    private readonly Action _retry;
    private readonly Action _close;
    private readonly Action _library;
    private readonly int _bpm;

    public RunSummaryViewModel(JudgingTally run, DayTally today, JudgingSettings settings, string difficulty, string title, LibraryItemTypeText type, int bpm,
        TimeSpan duration, Action retry, Action close, Action library, PerformResult? perform = null, DynamicsSummary? dynamics = null)
    {
        Grade = perform?.Grade;
        PerformText = perform is null ? "" : PerformLine(perform);
        _retry = retry;
        _close = close;
        _library = library;
        _bpm = bpm;
        var culture = CultureInfo.CurrentCulture;
        Title = title;
        Subtitle = string.Format(culture, SubtitleFormat, bpm, difficulty, duration.ToString(@"m\:ss", culture), perform is null ? Strings.PlayPractice : Strings.PlayPerform);
        HasType = type.Text.Length > 0;
        IsTechnique = type.IsTechnique;
        TypeText = type.Text;

        Accuracy = 100 * (run.Accuracy ?? 0);
        AccuracyText = Percent(Accuracy);
        AccuracyLabel = string.Format(culture, AccuracyLabelFormat, difficulty);
        ScoreText = run.Score is { } score ? Math.Round(score).ToString(culture) : "—";
        (MeanText, IsRushing, IsDragging) = run.Offsets is { } offsets
            ? (LiveFeedbackViewModel.Ms(offsets.MeanMs) + " (" + Tendency(offsets.MeanMs) + ")", offsets.MeanMs <= -LiveFeedbackViewModel.OnTimeMs,
                offsets.MeanMs >= LiveFeedbackViewModel.OnTimeMs)
            : ("—", false, false);
        SpreadText = run.Offsets is { Count: > 1 } spread ? Math.Round(spread.StandardDeviationMs).ToString(culture) + " ms" : "—";
        NotesText = run.Notes.ToString(culture) + " / " + run.Played.ToString(culture);
        (Perfect, Early, Late, Missed, Wrong) = (run.Perfect, run.Early, run.Late, run.Missed, run.Wrong);

        (_run, _perfectMs) = (run, settings.PerfectMs);
        Bars = Histogram(run.AllOffsets, settings.PerfectMs);
        HasMean = run.Offsets is not null;
        _meanMs = run.Offsets?.MeanMs ?? 0;
        MeanLabel = run.Offsets is { } m ? string.Format(culture, MeanFormat, LiveFeedbackViewModel.Ms(m.MeanMs)) : "";

        Groups = run.Groups.Select(g => new GroupRow(GroupName(g.Group), Percent(100 * g.Accuracy), 90 * g.Accuracy, g.Accuracy < 0.9,
            g.Offsets is { } go ? LiveFeedbackViewModel.Ms(go.MeanMs).Replace(" ms", "", StringComparison.Ordinal) : "—",
            g.Offsets is { MeanMs: <= -NotableMs },
            g.Offsets is { Count: > 1 } gs ? Math.Round(gs.StandardDeviationMs).ToString(culture) : "—",
            dynamics?.Spread.TryGetValue(g.Group, out var v) == true ? (v < DynamicsSettings.EvenSpread ? Strings.SummaryVelocityEven : Strings.SummaryVelocityUneven) : "—",
            dynamics?.Spread.TryGetValue(g.Group, out var u) == true && u >= DynamicsSettings.EvenSpread)).ToList();

        // Dynamics (#49): a separate score, and how far the accents and ghost notes stood out from the normal hits around them.
        var d = dynamics ?? DynamicsSummary.Empty;
        DynamicsScoreText = d.Score is { } dynamicsScore ? Math.Round(dynamicsScore).ToString(culture) : "—";
        DynamicsTip = d.Score is null ? Strings.SummaryDynamicsNone : string.Format(culture, DynamicsTipFormat, d.Correct, d.Judged);
        var parts = new List<string>();
        if (d.AccentContrast is { } accent)
            parts.Add(string.Format(culture, AccentsFormat, Signed(accent), Signed(DynamicsSettings.Default.AccentContrast)));
        if (d.GhostContrast is { } ghost)
            parts.Add(string.Format(culture, GhostsFormat, Signed(ghost), Signed(-DynamicsSettings.Default.GhostContrast)));
        DynamicsText = string.Join(" · ", parts);

        // Ornaments (#50): a separate score dimension, per kind.
        OrnamentsText = run.Ornaments.Count == 0 ? ""
            : string.Format(culture, OrnamentsFormat, run.Ornaments.Count(o => o.IsCorrect), run.Ornaments.Count) + " · " + string.Join(" · ",
                run.Ornaments.GroupBy(o => o.Kind).OrderBy(g => g.Key).Select(g => LiveFeedbackViewModel.OrnamentName(g.Key) + " " + g.Count(o => o.IsCorrect) + "/" + g.Count()));

        HiHatText = run.HiHatOpenClosed > 0 ? string.Format(culture, HiHatFormat, run.HiHatOpenClosed) : "";

        TodayText = string.Format(culture, TodayFormat, today.Runs, Percent(100 * (today.Total.Accuracy ?? 0)), Percent(100 * (today.BestAccuracy ?? 0)));
    }

    /// <summary>The grade of a Perform run played to the end (#40); null for practice runs.</summary>
    public PerformGrade? Grade { get; }

    public bool HasGrade => Grade is not null;
    public string GradeText => Grade?.ToString() ?? "";

    /// <summary>"Overall 91 · timing 92 · dynamics 80 · consistency 95 · ornaments 100" for a Perform run (#51); empty otherwise.</summary>
    public string PerformText { get; }

    public static string PerformLine(PerformResult r)
    {
        var culture = CultureInfo.CurrentCulture;
        string Score(double s) => Math.Round(s, MidpointRounding.AwayFromZero).ToString(culture);
        var parts = new List<string>
        {
            string.Format(culture, PerformOverallFormat, Score(r.Overall)), string.Format(culture, PerformTimingFormat, Score(r.Timing)),
        };
        if (r.Dynamics is { } d)
            parts.Add(string.Format(culture, PerformDynamicsFormat, Score(d)));
        if (r.Consistency is { } c)
            parts.Add(string.Format(culture, PerformConsistencyFormat, Score(c)));
        if (r.Ornaments is { } o)
            parts.Add(string.Format(culture, PerformOrnamentsFormat, Score(o)));
        return string.Join(" · ", parts);
    }

    /// <summary>Courses need at least an A (M7): the grade is shown in the accent colour from there on.</summary>
    /// <summary>The grade of a Perform run, else the grade band of the accuracy: the colour of the ring (#149).</summary>
    public string AccuracyGrade => Grade?.ToString() ?? AccuracyGrades.Band(Accuracy / 100);

    /// <summary>"accuracy · Normal" (#149): the difficulty it was judged at.</summary>
    public string AccuracyLabel { get; } = "";

    public string Title { get; }
    public string Subtitle { get; }
    public bool HasType { get; }
    public bool IsTechnique { get; }
    public string TypeText { get; }

    /// <summary>0–100.</summary>
    public double Accuracy { get; }
    public string AccuracyText { get; }

    /// <summary>The accuracy ring's arc in degrees.</summary>
    public double Sweep => 3.6 * Accuracy;
    public string ScoreText { get; }
    public string MeanText { get; }
    public bool IsRushing { get; }
    public bool IsDragging { get; }
    public string SpreadText { get; }
    public string NotesText { get; }
    public int Perfect { get; }
    public int Early { get; }
    public int Late { get; }
    public int Missed { get; }
    public int Wrong { get; }

    [ObservableProperty]
    private IReadOnlyList<HistogramBar> _bars = [];

    public double PerfectBandLeft => X(-_perfectMs);
    public double PerfectBandWidth => X(_perfectMs) - PerfectBandLeft;

    [ObservableProperty]
    private bool _hasMean;

    private double _meanMs;

    public double MeanX => X(Math.Clamp(_meanMs, -HistogramRangeMs, HistogramRangeMs));

    [ObservableProperty]
    private string _meanLabel = "";

    public IReadOnlyList<GroupRow> Groups { get; }
    public string TodayText { get; }

    /// <summary>The rounds of a loop (#41): "4 rounds · 2 clean · best 98 %" and the accuracy of each; empty without a loop.</summary>
    public string LoopsText { get; init; } = "";

    /// <summary>The pass rule at the run's tempo (#53); null when no complete run counted at it.</summary>
    public PassCard? Pass { get; init; }

    public bool HasPass => Pass is not null;

    public bool HasLoops => LoopsText.Length > 0;

    /// <summary>Gap click (#44): the drift in the clicked and in the silent bars; empty when no bar was silent.</summary>
    public string GapText { get; init; } = "";

    public bool HasGap => GapText.Length > 0;

    /// <summary>The hi-hat warning of lenient judging (#48): notes counted although played open / closed against the notes; empty when none.</summary>
    public string HiHatText { get; }

    public bool HasHiHatWarning => HiHatText.Length > 0;

    /// <summary>The text of <see cref="LoopsText"/> for the complete rounds of a run (✓: a clean round, #131).</summary>
    public static string Loops(IReadOnlyList<JudgingTally> rounds, double minPerfectShare = JudgingTally.CleanRoundPerfectShare)
    {
        if (rounds.Count == 0)
            return "";
        var head = string.Format(CultureInfo.CurrentCulture, LoopsFormat, rounds.Count, rounds.Count(r => r.IsCleanRound(minPerfectShare)), Percent(100 * rounds.Max(r => r.Accuracy ?? 0)));
        return head + "\n" + string.Join(" · ", rounds.Select(r => Percent(100 * (r.Accuracy ?? 0)) + (r.IsCleanRound(minPerfectShare) ? " ✓" : "")));
    }

    /// <summary>The dynamics score (#49), "—" when no note could be judged.</summary>
    public string DynamicsScoreText { get; }

    public string DynamicsTip { get; }

    /// <summary>"Accents +12 % (target +25 %) · ghosts −35 % (target −40 %)"; empty without accents or ghost notes.</summary>
    public string DynamicsText { get; }

    public bool HasDynamics => DynamicsText.Length > 0;

    /// <summary>"5 of 6 ornaments as notated · Flam 3/3 · Drag 1/2 · Buzz 1/1"; empty without ornaments (#50).</summary>
    public string OrnamentsText { get; }

    public bool HasOrnaments => OrnamentsText.Length > 0;

    private static string Signed(double share) => (share >= 0 ? "+" : "−") + Math.Round(Math.Abs(100 * share)).ToString(CultureInfo.CurrentCulture) + " %";

    // A share as a size without its sign, for sentences that say the direction in words ("4 % louder", #186).
    private static string Size(double share) => Math.Round(Math.Abs(100 * share)).ToString(CultureInfo.CurrentCulture) + " %";

    /// <summary>Loops a written bar slower in the play view (#59); set by the play view.</summary>
    public Action<int>? PractiseBar { get; set; }

    /// <summary>The tempo the worst bars are practised at.</summary>
    public int WorstBarBpm => PlayPageViewModel.WorstBarBpm(_bpm);

    /// <summary>"Click a bar to loop it at 70 BPM" (mockup 04).</summary>
    public string WorstBarsHint => string.Format(CultureInfo.CurrentCulture, WorstBarsHintFormat, WorstBarBpm);

    /// <summary>"Loop bar 2 at 70 BPM"; why the button is off when no bar went badly.</summary>
    public string WorstBarsTip => HasWorstBars
        ? string.Format(CultureInfo.CurrentCulture, PractiseBarFormat, WorstBars[0].Bar + 1, WorstBarBpm) : Strings.SummaryNoWorstBars;

    [RelayCommand(CanExecute = nameof(CanPractiseWorst))]
    private void PractiseWorst() => PractiseBar?.Invoke(WorstBars[0].Bar);

    private bool CanPractiseWorst() => HasWorstBars && PractiseBar is not null;

    [RelayCommand]
    private void PractiseWorstBar(WorstBarRow? row)
    {
        if (row is not null)
            PractiseBar?.Invoke(row.Bar);
    }

    /// <summary>Another preset for the next runs (#113), filled in once the run is stored; null when the runs do not call for one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestion))]
    private PresetSuggestion? _suggestion;

    public bool HasSuggestion => Suggestion is not null;

    /// <summary>Switches to the suggested preset (set with <see cref="Suggestion"/>).</summary>
    public Action<PresetSuggestion>? ApplySuggestion { get; set; }

    [RelayCommand]
    private void TakeSuggestion()
    {
        if (Suggestion is { } suggestion)
            ApplySuggestion?.Invoke(suggestion);
        Suggestion = null;
    }

    [RelayCommand]
    private void Retry() => _retry();

    [RelayCommand]
    private void Close() => _close();

    [RelayCommand]
    private void Library() => _library();

    internal static string Percent(double value) => Math.Round(value).ToString(CultureInfo.CurrentCulture) + " %";

    private static string Tendency(double mean) =>
        Math.Abs(mean) < LiveFeedbackViewModel.OnTimeMs ? Strings.PlayOnTime : mean < 0 ? Strings.PlayRushing : Strings.PlayDragging;

    private double X(double ms) => (ms + HistogramRangeMs) / (2 * HistogramRangeMs) * ChartWidth;

    /// <summary>The ms marks under the histogram (−60 … +60) and where they go (the outer ones kept inside the chart).</summary>
    public IReadOnlyList<DriftMark> HistogramAxis =>
        [.. new[] { -60, -30, 0, 30, 60 }.Select(ms => new DriftMark(Math.Clamp(X(ms), 16, ChartWidth - 16), ms == 0 ? "0" : ms.ToString("+0;−0", CultureInfo.CurrentCulture)))];

    public double ZeroX => X(0);

    // 5 ms bins from −60 to +60 ms (hits beyond go to the outer bins), scaled to the fullest bin.
    internal static IReadOnlyList<HistogramBar> Histogram(IReadOnlyList<double> offsets, double perfectMs)
    {
        var count = (int)(2 * HistogramRangeMs / HistogramBinMs);
        var bins = new int[count];
        foreach (var o in offsets)
            bins[Math.Clamp((int)Math.Floor((o + HistogramRangeMs) / HistogramBinMs), 0, count - 1)]++;
        var max = Math.Max(1, bins.Max());
        return bins.Select((n, i) =>
        {
            var centre = -HistogramRangeMs + (i + 0.5) * HistogramBinMs;
            var perfect = Math.Abs(centre) <= perfectMs;
            return new HistogramBar(n == 0 ? 2 : Math.Max(3, HistogramHeight * n / max), perfect, !perfect && centre < 0, !perfect && centre > 0);
        }).ToList();
    }

    public static string GroupName(InstrumentGroup group) => group switch
    {
        InstrumentGroup.Kick => Strings.InstrumentKick,
        InstrumentGroup.Snare => Strings.InstrumentSnare,
        InstrumentGroup.HiHat => Strings.InstrumentHiHat,
        InstrumentGroup.Toms => Strings.GroupToms,
        InstrumentGroup.Crashes => Strings.GroupCrashes,
        InstrumentGroup.Ride => Strings.InstrumentRide,
        _ => Strings.InstrumentOther,
    };
}

/// <summary>The item type as shown in the summary header (empty for an unsaved exercise).</summary>
public readonly record struct LibraryItemTypeText(string Text, bool IsTechnique);
