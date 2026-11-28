using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Editing;

namespace Drumpilot.App.Controls;

/// <summary>One row of the step grid: instrument label and its cells.</summary>
public sealed record StepGridRow(string Label, IReadOnlyList<GridCell> Cells);

/// <summary>Everything the step grid draws for the current bar.</summary>
/// <param name="Steps">The columns, beat by beat; beats may have different step counts (straight or triplet, #15).</param>
/// <param name="Sticking">Sticking letters per step.</param>
public sealed record StepGridModel(IReadOnlyList<StepGridRow> Rows, IReadOnlyList<GridStep> Steps,
    IReadOnlyList<string> Sticking, string StickingLabel, int CursorRow, int CursorStep)
{
    public int Beats => Steps.Count == 0 ? 0 : Steps[^1].Beat + 1;
}

/// <summary>A cell event of the step grid.</summary>
/// <param name="Erase">The stroke was started with the right mouse button: it removes notes (#96).</param>
public sealed class StepGridCellEventArgs(int row, int step, bool erase = false) : EventArgs
{
    public bool Erase { get; } = erase;
    public int Row { get; } = row;
    public int Step { get; } = step;
}

/// <summary>
/// The step grid of the editor (#13), drawn as in the editor mockup: instrument rows × steps, the colour shows the dynamic,
/// the symbol the articulation, an orange outline the cursor. Press starts a stroke; dragging over further cells continues it.
/// </summary>
public sealed class StepGridView : Control
{
    public static readonly StyledProperty<StepGridModel?> ModelProperty = AvaloniaProperty.Register<StepGridView, StepGridModel?>(nameof(Model));

    /// <summary>The step that sounds now during playback (#23); -1 when not playing this bar.</summary>
    public static readonly StyledProperty<int> PlayStepProperty = AvaloniaProperty.Register<StepGridView, int>(nameof(PlayStep), -1);

    private const double LabelWidth = 120;
    private const double HeaderHeight = 22;
    private const double CellHeight = 34;
    private const double Gap = 3;
    private const double StickingHeight = 24;

    // Mockup colours (docs/mockups/src/10-editor.html); the same in both themes, like the feedback colours.
    private static readonly IBrush OnBrush = new SolidColorBrush(Color.Parse("#3F6FD8"));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#1D3F8F"));
    private static readonly IBrush GhostBrush = new SolidColorBrush(Color.Parse("#B9CDF5"));
    private static readonly IPen GhostPen = new Pen(new SolidColorBrush(Color.Parse("#9DB8EE")));
    private static readonly IBrush GhostInk = new SolidColorBrush(Color.Parse("#1D3F8F"));
    private static readonly IPen CursorPen = new Pen(new SolidColorBrush(Color.Parse("#F59E0B")), 3);
    private static readonly IBrush PlayBrush = new SolidColorBrush(Color.Parse("#3F6FD8"), 0.18);
    private static readonly Typeface Face = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface LabelFace = new(FontFamily.Default);
    private static readonly Typeface HeaderFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);

    private bool _painting;
    private bool _erasing;
    private (int Row, int Step)? _lastPainted;

    static StepGridView()
    {
        AffectsMeasure<StepGridView>(ModelProperty);
        AffectsRender<StepGridView>(ModelProperty, PlayStepProperty);
        FocusableProperty.OverrideDefaultValue<StepGridView>(true);
    }

    public StepGridModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public int PlayStep
    {
        get => GetValue(PlayStepProperty);
        set => SetValue(PlayStepProperty, value);
    }

    /// <summary>A cell was pressed: the stroke starts here.</summary>
    public event EventHandler<StepGridCellEventArgs>? StrokeStarted;

    /// <summary>The pointer moved onto another cell while pressed.</summary>
    public event EventHandler<StepGridCellEventArgs>? StrokeContinued;

    public event EventHandler? StrokeEnded;

    /// <summary>The count label of a beat was clicked (switches the beat between straight and triplets).</summary>
    public event EventHandler<int>? BeatClicked;

    protected override Size MeasureOverride(Size availableSize)
    {
        var rows = Model?.Rows.Count ?? 0;
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        return new Size(width, HeaderHeight + rows * (CellHeight + Gap) + StickingHeight);
    }

    // Every beat has the same width, its steps share it: a triplet beat lines up with a straight one.
    private double BeatWidth(StepGridModel m) => m.Beats == 0 ? 0 : (Bounds.Width - LabelWidth - (m.Beats - 1) * Gap) / m.Beats;

    private Rect CellRect(StepGridModel m, int row, int stepIndex)
    {
        var step = m.Steps[stepIndex];
        var beatWidth = BeatWidth(m);
        var w = (beatWidth - (step.StepsInBeat - 1) * Gap) / step.StepsInBeat;
        var x = LabelWidth + step.Beat * (beatWidth + Gap) + step.IndexInBeat * (w + Gap);
        return new Rect(x, HeaderHeight + row * (CellHeight + Gap), w, CellHeight);
    }

    private int? StepAt(StepGridModel m, double x)
    {
        if (m.Beats == 0 || x < LabelWidth)
            return null;
        var beatWidth = BeatWidth(m);
        var beat = (int)((x - LabelWidth) / (beatWidth + Gap));
        if (beat >= m.Beats)
            return null;
        var first = m.Steps.ToList().FindIndex(s => s.Beat == beat);
        var count = m.Steps[first].StepsInBeat;
        var within = x - LabelWidth - beat * (beatWidth + Gap);
        return first + Math.Min(count - 1, (int)(within / (beatWidth / count)));
    }

    private (int Row, int Step)? HitTest(Point p)
    {
        if (Model is not { } m || p.Y < HeaderHeight || StepAt(m, p.X) is not { } step)
            return null;
        var row = (int)((p.Y - HeaderHeight) / (CellHeight + Gap));
        return row < m.Rows.Count ? (row, step) : null;
    }

    public override void Render(DrawingContext context)
    {
        if (Model is not { } m)
            return;
        var ink = Resource("InkBrush", Brushes.Black);
        var muted = Resource("MutedBrush", Brushes.Gray);
        var surface2 = Resource("Surface2Brush", Brushes.WhiteSmoke);
        var line = Resource("LineBrush", Brushes.LightGray);
        var shade = new SolidColorBrush(Mix(surface2, line, 0.3)); // beats 1, 3, … as in the mockup
        var linePen = new Pen(line);

        var steps = m.Steps.Count;
        // The playing step: a band behind its column, so the cells stay readable.
        if (PlayStep >= 0 && PlayStep < steps && m.Rows.Count > 0)
        {
            var top = CellRect(m, 0, PlayStep);
            var bottom = CellRect(m, m.Rows.Count - 1, PlayStep);
            context.DrawRectangle(PlayBrush, null, new Rect(top.X - 2, 0, top.Width + 4, bottom.Bottom + 2), 6, 6);
        }
        for (var s = 0; s < steps; s++)
        {
            var r = CellRect(m, 0, s);
            var step = m.Steps[s];
            DrawCentred(context, step.Label, HeaderFace, 11, step.IndexInBeat == 0 ? ink : muted, new Point(r.Center.X, HeaderHeight / 2));
        }

        for (var row = 0; row < m.Rows.Count; row++)
        {
            var cells = m.Rows[row].Cells;
            var rowRect = CellRect(m, row, 0);
            DrawText(context, m.Rows[row].Label, LabelFace, 13, ink, new Point(0, rowRect.Center.Y));
            for (var s = 0; s < steps && s < cells.Count; s++)
            {
                var cell = cells[s];
                var r = CellRect(m, row, s);
                var (fill, pen, symbolInk) = Style(cell, m.Steps[s].Beat % 2 == 0 ? shade : surface2, linePen);
                context.DrawRectangle(fill, pen, r, 6, 6);
                if (cell.IsSet)
                    DrawCentred(context, NoteText.CellSymbol(cell), Face, 13, symbolInk, r.Center);
                else if (cell.HasOffGridNotes)
                    context.DrawEllipse(muted, null, r.Center, 2.5, 2.5); // notes between the steps of this grid
                // Small hand marker where sticking is set (#96).
                if (cell.IsSet && cell.Notes[0].Sticking != Core.Music.Sticking.None)
                    DrawCentred(context, cell.Notes[0].Sticking == Core.Music.Sticking.Right ? "R" : "L", HeaderFace, 9, symbolInk,
                        new Point(r.Right - 7, r.Bottom - 8));
            }
        }
        // The cursor last, so neighbouring cells do not cover its outline.
        if (m.CursorRow < m.Rows.Count && m.CursorStep < steps)
            context.DrawRectangle(null, CursorPen, CellRect(m, m.CursorRow, m.CursorStep).Inflate(1.5), 7, 7);

        var stickingY = HeaderHeight + m.Rows.Count * (CellHeight + Gap) + StickingHeight / 2;
        DrawText(context, m.StickingLabel, LabelFace, 13, muted, new Point(0, stickingY));
        for (var s = 0; s < steps && s < m.Sticking.Count; s++)
            DrawCentred(context, m.Sticking[s], Face, 13, muted, new Point(CellRect(m, 0, s).Center.X, stickingY));
    }

    private static (IBrush Fill, IPen? Pen, IBrush Ink) Style(GridCell cell, IBrush empty, IPen line)
    {
        if (!cell.IsSet)
            return (empty, line, Brushes.White);
        return cell.Notes[0].Dynamic switch
        {
            Core.Music.Dynamic.Accent => (AccentBrush, null, Brushes.White),
            Core.Music.Dynamic.Ghost => (GhostBrush, GhostPen, GhostInk),
            _ => (OnBrush, null, Brushes.White),
        };
    }

    private IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private static Color Mix(IBrush a, IBrush b, double t)
    {
        var ca = (a as ISolidColorBrush)?.Color ?? Colors.WhiteSmoke;
        var cb = (b as ISolidColorBrush)?.Color ?? Colors.LightGray;
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromRgb(M(ca.R, cb.R), M(ca.G, cb.G), M(ca.B, cb.B));
    }

    private static FormattedText Format(string text, Typeface face, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush);

    private static void DrawCentred(DrawingContext context, string text, Typeface face, double size, IBrush brush, Point centre)
    {
        if (text.Length == 0)
            return;
        var t = Format(text, face, size, brush);
        context.DrawText(t, new Point(centre.X - t.Width / 2, centre.Y - t.Height / 2));
    }

    private static void DrawText(DrawingContext context, string text, Typeface face, double size, IBrush brush, Point leftCentre)
    {
        var t = Format(text, face, size, brush);
        context.DrawText(t, new Point(leftCentre.X, leftCentre.Y - t.Height / 2));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus(); // takes focus from the title box, so the grid shortcuts work
        var point = e.GetPosition(this);
        if (point.Y < HeaderHeight && Model is { } m && StepAt(m, point.X) is { } labelStep)
        {
            BeatClicked?.Invoke(this, m.Steps[labelStep].Beat);
            e.Handled = true;
            return;
        }
        var properties = e.GetCurrentPoint(this).Properties;
        if (!(properties.IsLeftButtonPressed || properties.IsRightButtonPressed) || HitTest(e.GetPosition(this)) is not { } hit)
            return;
        _erasing = properties.IsRightButtonPressed;
        _painting = true;
        _lastPainted = hit;
        e.Pointer.Capture(this);
        StrokeStarted?.Invoke(this, new StepGridCellEventArgs(hit.Row, hit.Step, _erasing));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_painting || HitTest(e.GetPosition(this)) is not { } hit || hit == _lastPainted)
            return;
        _lastPainted = hit;
        StrokeContinued?.Invoke(this, new StepGridCellEventArgs(hit.Row, hit.Step, _erasing));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndStroke(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndStroke(null);
    }

    private void EndStroke(IPointer? pointer)
    {
        if (!_painting)
            return;
        _painting = false;
        _lastPainted = null;
        pointer?.Capture(null);
        StrokeEnded?.Invoke(this, EventArgs.Empty);
    }
}
