using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Drumpilot.App.Controls;

/// <summary>A strength bar (#162): from <paramref name="Left"/> at height <paramref name="Y"/>, as long as the hit was hard.</summary>
public readonly record struct StrengthBar(double Left, double Y, double Length, Color Colour);

/// <summary>
/// The strength of the played hits (#162, owner decision): a thin horizontal bar per hit at the right end of the row being played, at
/// its instrument's staff line; its length is the velocity, its colour the rating. Like a VU meter (#204) it falls back from there at
/// a steady rate until nothing is left; a new hit sets it again. Nothing is drawn where nothing was played (no border, no
/// background). An overlay over the notation; it takes no clicks.
/// </summary>
public sealed class StrengthLane : Control
{
    /// <summary>The longest bar (velocity 127), in px.</summary>
    public const double MaxLength = 28;

    /// <summary>The bar's height: thin, so it reads as a line beside the staff.</summary>
    public const double Thickness = 3;

    public StrengthLane() => IsHitTestVisible = false;

    private IReadOnlyList<StrengthBar> _bars = [];

    /// <summary>The bars in this control's coordinates; setting them redraws.</summary>
    public IReadOnlyList<StrengthBar> Bars
    {
        get => _bars;
        set
        {
            if (_bars.SequenceEqual(value))
                return;
            _bars = value;
            InvalidateVisual();
        }
    }

    /// <summary>The length of a hit of this velocity (0–127): at least a stub, so a very soft hit still shows.</summary>
    public static double LengthOf(int velocity) => Math.Max(3, MaxLength * Math.Clamp(velocity, 0, 127) / 127.0);

    /// <summary>The time a full-length bar takes to fall back to nothing (#204; owner: a little slower than 1 s, #205); a shorter one
    /// is gone sooner.</summary>
    public static readonly TimeSpan FallTime = TimeSpan.FromSeconds(1.5);

    /// <summary>The length of a hit's bar <paramref name="elapsed"/> after it was played (#204): its <see cref="LengthOf"/>, falling at
    /// <see cref="MaxLength"/> per <see cref="FallTime"/>; 0 = gone.</summary>
    public static double LengthAfter(int velocity, TimeSpan elapsed) =>
        Math.Max(0, LengthOf(velocity) - MaxLength * Math.Max(0, elapsed.Ticks) / FallTime.Ticks);

    public override void Render(DrawingContext context)
    {
        foreach (var bar in _bars)
            context.FillRectangle(new SolidColorBrush(bar.Colour), new Rect(bar.Left, bar.Y - Thickness / 2, bar.Length, Thickness), (float)(Thickness / 2));
    }
}
