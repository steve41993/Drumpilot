using System.Globalization;
using System.Text;
using Drumpilot.App.Resources;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// Tempo progress towards the goal (#53) as the library shows it and the play view's Practice too (owner): a bar from 0 to the goal
/// tempo, "best 76" / "✓ reached" / "not started" on the left, "goal 90" (or "orig. 92" for a song) on the right.
/// </summary>
public sealed record TempoProgress(double? BestCleanBpm, double? GoalTempo, bool IsTechnique)
{
    private static readonly CompositeFormat GoalFormat = CompositeFormat.Parse(Strings.LibraryGoal);
    private static readonly CompositeFormat OriginalFormat = CompositeFormat.Parse(Strings.LibraryOriginal);
    private static readonly CompositeFormat BestCleanFormat = CompositeFormat.Parse(Strings.LibraryBestCleanRow);

    public bool Reached => BestCleanBpm is { } best && GoalTempo is { } goal && best >= goal - 1e-9;

    public string Left => Reached ? Strings.LibraryGoalReached
        : BestCleanBpm is { } best ? string.Format(CultureInfo.CurrentCulture, BestCleanFormat, best) : Strings.LibraryNotStarted;

    /// <summary>The best clean tempo as a share of the goal tempo, 0–1.</summary>
    public double Share => BestCleanBpm is { } best && GoalTempo is > 0 and var goal ? Math.Min(1, best / goal) : 0;

    public string Right => GoalTempo is not { } tempo ? ""
        : string.Format(CultureInfo.CurrentCulture, IsTechnique ? GoalFormat : OriginalFormat, tempo);
}
