using System.Globalization;
using System.Text;
using Drumpilot.App.Resources;
using Drumpilot.Core.Judging;

namespace Drumpilot.App.Services;

/// <summary>
/// An accuracy as it is shown (#149): with the difficulty it was played at ("92 % (Normal)"), and the grade band its percentage
/// falls in (the F–S scale of docs/judging.md#perform-grade: S from 90, A from 80 …), which colours its bar.
/// </summary>
public static class AccuracyGrades
{
    private static readonly CompositeFormat WithDifficulty = CompositeFormat.Parse(Strings.AccuracyWithDifficulty);
    private static readonly CompositeFormat Plain = CompositeFormat.Parse(Strings.LibraryAccuracyValue);

    /// <summary>"92 % (Normal)"; without a difficulty only "92 %".</summary>
    public static string Text(double accuracy, string? difficulty) => string.IsNullOrWhiteSpace(difficulty)
        ? string.Format(CultureInfo.CurrentCulture, Plain, 100 * accuracy)
        : string.Format(CultureInfo.CurrentCulture, WithDifficulty, 100 * accuracy, difficulty);

    /// <summary>The grade letter of an accuracy (0–1), "" without one.</summary>
    public static string Band(double? accuracy) => accuracy is { } a ? PerformGrades.Of(100 * a, missed: 0).ToString() : "";
}
