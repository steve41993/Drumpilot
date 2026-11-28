using System.Globalization;
using System.Text;
using Drumpilot.App.Resources;
using Drumpilot.Core.Judging;
using Drumpilot.Data;

namespace Drumpilot.App.Services;

/// <summary>A suggested difficulty for the next runs and why (#113).</summary>
public sealed record PresetSuggestion(Difficulty To, bool IsHarder, string Text, string ButtonText)
{
    /// <summary>The runs it looks at: the last this many of the item on the current preset.</summary>
    public const int Runs = 5;

    /// <summary>Harder when every one of them had at least this share of Perfect notes at the goal tempo or faster.</summary>
    public const double HarderPerfectShare = 0.95;

    /// <summary>Easier when every one of them stayed below this share of Perfect notes.</summary>
    public const double EasierPerfectShare = 0.60;

    private static readonly CompositeFormat HarderFormat = CompositeFormat.Parse(Strings.SuggestHarder);
    private static readonly CompositeFormat EasierFormat = CompositeFormat.Parse(Strings.SuggestEasier);
    private static readonly CompositeFormat SwitchFormat = CompositeFormat.Parse(Strings.SuggestSwitch);

    private static readonly Difficulty[] Ladder = [Difficulty.Easy, Difficulty.Normal, Difficulty.Hard, Difficulty.Pro];

    /// <summary>
    /// The owner's rule (#113): after the last <see cref="Runs"/> runs of the same item on the current preset: harder if all of them
    /// had ≥ 95 % Perfect at the goal tempo (a song's own tempo), easier if all of them were below 60 % Perfect. Only Practice runs
    /// that judged at least the notes of one pass through the item count (a song played to the end, a technique's loop played once
    /// round; Perform is always judged at Pro and wait mode does not judge timing); Custom windows get no suggestion.
    /// </summary>
    /// <param name="runs">The item's stored runs, any order.</param>
    /// <param name="current">The preset in use.</param>
    /// <param name="label">The label of a preset, as runs store it ("Normal").</param>
    /// <param name="goalBpm">The item's goal tempo, or the song's tempo.</param>
    /// <param name="passNotes">The notes of one pass through the item.</param>
    public static PresetSuggestion? For(IEnumerable<PracticeRun> runs, Difficulty current, Func<Difficulty, string> label, double goalBpm, int passNotes)
    {
        var step = Array.IndexOf(Ladder, current);
        if (step < 0)
            return null;
        var name = label(current);
        var last = runs.Where(r => r.Mode == RunMode.Practice && r.Notes > 0 && r.Notes >= passNotes && r.Difficulty == name)
            .OrderByDescending(r => (r.EndedAt, r.Id)).Take(Runs).ToList();
        if (last.Count < Runs)
            return null;
        static double PerfectShare(PracticeRun r) => (double)r.Perfect / r.Notes;
        var culture = CultureInfo.CurrentCulture;
        if (step < Ladder.Length - 1 && last.All(r => PerfectShare(r) >= HarderPerfectShare && r.Bpm >= Math.Round(goalBpm)))
        {
            var to = Ladder[step + 1];
            return new(to, true, string.Format(culture, HarderFormat, Runs, name, label(to)), string.Format(culture, SwitchFormat, label(to)));
        }
        if (step > 0 && last.All(r => PerfectShare(r) < EasierPerfectShare))
        {
            var to = Ladder[step - 1];
            return new(to, false, string.Format(culture, EasierFormat, Runs, name, label(to)), string.Format(culture, SwitchFormat, label(to)));
        }
        return null;
    }
}
