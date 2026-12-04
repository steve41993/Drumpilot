using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Threading;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.App.Controls;

/// <summary>
/// Shows a <see cref="Song"/> as drum notation. Rendering runs in the background (debounced on size changes) at the screen's
/// pixel density; <see cref="Layout"/> exposes noteheads, beats and measures in control coordinates for overlays.
/// </summary>
public sealed class NotationView : Control
{
    public static readonly StyledProperty<Song?> SongProperty = AvaloniaProperty.Register<NotationView, Song?>(nameof(Song));
    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<NotationView, double>(nameof(Zoom), 1.0);

    /// <summary>Measures per system; 0 = fit to width.</summary>
    public static readonly StyledProperty<int> BarsPerRowProperty = AvaloniaProperty.Register<NotationView, int>(nameof(BarsPerRow));

    public static readonly StyledProperty<StickingPlacement> StickingProperty =
        AvaloniaProperty.Register<NotationView, StickingPlacement>(nameof(Sticking));

    /// <summary>Page (systems stacked) or one horizontal strip that grows to the right (editor preview).</summary>
    public static readonly StyledProperty<NotationLayoutMode> ModeProperty = AvaloniaProperty.Register<NotationView, NotationLayoutMode>(nameof(Mode));

    /// <summary>Written measure drawn with a highlight band (the bar being edited); -1 for none.</summary>
    public static readonly StyledProperty<int> HighlightMeasureProperty = AvaloniaProperty.Register<NotationView, int>(nameof(HighlightMeasure), -1);

    /// <summary>The written measures of the loop (#41), in played order: a band over them, A at the first and B at the last; null for none.</summary>
    public static readonly StyledProperty<IReadOnlyList<int>?> LoopMeasuresProperty = AvaloniaProperty.Register<NotationView, IReadOnlyList<int>?>(nameof(LoopMeasures));

    /// <summary>Written measures with notes that may not be playable (#127): an orange band and a warning sign above them; null for none.</summary>
    public static readonly StyledProperty<IReadOnlyList<int>?> WarningMeasuresProperty = AvaloniaProperty.Register<NotationView, IReadOnlyList<int>?>(nameof(WarningMeasures));

    /// <summary>The note selected in the editor, outlined like the grid cursor (#96); null for none.</summary>
    public static readonly StyledProperty<NoteRef?> SelectedNoteProperty = AvaloniaProperty.Register<NotationView, NoteRef?>(nameof(SelectedNote));

    /// <summary>Colours of the live-feedback layers (#29); when set, the page is also rendered once per colour with coloured noteheads.</summary>
    public static readonly StyledProperty<IReadOnlyList<Color>?> FeedbackColorsProperty =
        AvaloniaProperty.Register<NotationView, IReadOnlyList<Color>?>(nameof(FeedbackColors));

    // Paper and overlay ink follow the theme (#105); the feedback and highlight colours are the same in both.
    private static readonly IBrush DarkPaper = new SolidColorBrush(Color.Parse("#1B1E24"));
    private static readonly IBrush DarkInk = new SolidColorBrush(Color.Parse("#E8EAED"));

    private bool IsDark => ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
    private IBrush Paper => IsDark ? DarkPaper : Brushes.White;
    private IBrush Ink => IsDark ? DarkInk : Brushes.Black;

    private static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.Parse("#F59E0B")), 2);
    private static readonly IBrush SelectionFill = new SolidColorBrush(Color.FromArgb(0x40, 0xF5, 0x9E, 0x0B));
    private static readonly IBrush HighlightFill = new SolidColorBrush(Color.FromArgb(0x1C, 0x5B, 0x9C, 0xF6));
    private static readonly IPen HighlightLine = new Pen(new SolidColorBrush(Color.FromRgb(0x5B, 0x9C, 0xF6)), 3);
    private static readonly IBrush LoopInk = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
    // Bars that may not be playable (#127): the Late orange of the feedback colours, light.
    private static readonly IBrush WarningFill = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0x8A, 0x00));
    private static readonly IPen WarningLine = new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x00)), 3);
    private static readonly IBrush WarningInk = new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x00));
    private static readonly Typeface LoopFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
    // Wrong hits in the theme's WrongBrush (Theme.axaml).
    private static readonly IBrush LightGhost = new SolidColorBrush(Color.FromArgb(0xD0, 0x5F, 0x66, 0x70));
    private static readonly IBrush DarkGhost = new SolidColorBrush(Color.FromArgb(0xD0, 0xAE, 0xB4, 0xBD));

    private static readonly Typeface SymbolFace = new("Times New Roman");
    private static readonly Typeface StickingFace = new("Segoe UI", FontStyle.Normal, FontWeight.SemiBold);

    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private List<(Rect Rect, Bitmap Bitmap)> _tiles = [];
    private List<List<(Rect Rect, Bitmap Bitmap)>> _layers = [];
    private int _renderVersion;
    private int _rendersInFlight;
    private int _layerRendersInFlight;
    private double _renderedWidth = -1;

    static NotationView()
    {
        AffectsMeasure<NotationView>(SongProperty, ZoomProperty, BarsPerRowProperty, StickingProperty, ModeProperty, FeedbackColorsProperty);
        AffectsRender<NotationView>(HighlightMeasureProperty, SelectedNoteProperty, LoopMeasuresProperty, WarningMeasuresProperty);
    }

    public NotationView()
    {
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            StartRender();
        };
        ActualThemeVariantChanged += (_, _) => ScheduleRender(); // light or dark notation (#105)
        EffectiveViewportChanged += (_, e) => ViewportChanged(e.EffectiveViewport);
        _symbolLayer = new SymbolLayer(this) { IsHitTestVisible = false };
        VisualChildren.Add(_symbolLayer);
    }

    // #226: what is drawn over the page are visuals of their own, which the renderer keeps until they change: the symbols (made
    // once per layout and part of the page) and, per bar, its judged heads, their timing marks and its wrong hits. A hit redraws only
    // its bar. Drawing all judged heads and symbols at every hit made garbage that grew with the page (each head a bitmap reference
    // with a finalizer; Avalonia shapes a FormattedText anew at every draw), and its collections were heard as crackles on a 128-sample
    // buffer.
    private readonly SymbolLayer _symbolLayer;
    private readonly Dictionary<int, FeedbackPatch> _patches = [];
    private Dictionary<int, List<NoteLayout>> _notesByMeasure = [];
    private IReadOnlyList<GhostMark>? _ghostSource;
    private int _ghostsAssigned;

    private sealed class SymbolLayer(NotationView owner) : Control
    {
        public override void Render(DrawingContext context) => owner.DrawSymbols(context);
    }

    // The feedback of one written bar; drawn in the coordinates of the page (it is arranged over all of it).
    private sealed class FeedbackPatch(NotationView owner, int measureIndex) : Control
    {
        public long Signature = long.MinValue;
        public readonly List<GhostMark> Ghosts = [];

        public override void Render(DrawingContext context) => owner.DrawPatch(context, measureIndex, this);
    }

    // #225: the symbols are drawn only where they can be seen: the part of the control in its scroll viewer and half as much again on
    // every side, so that scrolling only redraws them once the view leaves that.
    private Rect _drawn = Infinite;
    private static readonly Rect Infinite = new(double.MinValue / 4, double.MinValue / 4, double.MaxValue / 2, double.MaxValue / 2);

    private void ViewportChanged(Rect viewport)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return; // not in sight: keep what was drawn
        if (_drawn.Contains(viewport))
            return;
        _drawn = viewport.Inflate(new Thickness(viewport.Width / 2, viewport.Height / 2));
        _symbolLayer.InvalidateVisual();
    }

    public Song? Song
    {
        get => GetValue(SongProperty);
        set => SetValue(SongProperty, value);
    }

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    public int BarsPerRow
    {
        get => GetValue(BarsPerRowProperty);
        set => SetValue(BarsPerRowProperty, value);
    }

    public StickingPlacement Sticking
    {
        get => GetValue(StickingProperty);
        set => SetValue(StickingProperty, value);
    }

    public NotationLayoutMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public int HighlightMeasure
    {
        get => GetValue(HighlightMeasureProperty);
        set => SetValue(HighlightMeasureProperty, value);
    }

    public IReadOnlyList<int>? WarningMeasures
    {
        get => GetValue(WarningMeasuresProperty);
        set => SetValue(WarningMeasuresProperty, value);
    }

    public IReadOnlyList<int>? LoopMeasures
    {
        get => GetValue(LoopMeasuresProperty);
        set => SetValue(LoopMeasuresProperty, value);
    }

    public NoteRef? SelectedNote
    {
        get => GetValue(SelectedNoteProperty);
        set => SetValue(SelectedNoteProperty, value);
    }

    public IReadOnlyList<Color>? FeedbackColors
    {
        get => GetValue(FeedbackColorsProperty);
        set => SetValue(FeedbackColorsProperty, value);
    }

    /// <summary>Judged noteheads and the index of their <see cref="FeedbackColors"/> layer; call <see cref="FeedbackChanged"/> after a change.</summary>
    public IReadOnlyDictionary<NoteRef, int>? FeedbackHeads { get; set; }

    /// <summary>Judged heads by binding (#58: the worst bars of the run summary): sets <see cref="FeedbackHeads"/> and redraws.</summary>
    public static readonly StyledProperty<IReadOnlyDictionary<NoteRef, int>?> JudgedHeadsProperty =
        AvaloniaProperty.Register<NotationView, IReadOnlyDictionary<NoteRef, int>?>(nameof(JudgedHeads));

    public IReadOnlyDictionary<NoteRef, int>? JudgedHeads
    {
        get => GetValue(JudgedHeadsProperty);
        set => SetValue(JudgedHeadsProperty, value);
    }

    /// <summary>
    /// #213: missed notes whose hit came too far off (true = too early, false = too late): they get the ◀ / ▶ of an early or late hit
    /// beside their red head, in the Early or Late colour.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyDictionary<NoteRef, bool>?> OffTimeHeadsProperty =
        AvaloniaProperty.Register<NotationView, IReadOnlyDictionary<NoteRef, bool>?>(nameof(OffTimeHeads));

    public IReadOnlyDictionary<NoteRef, bool>? OffTimeHeads
    {
        get => GetValue(OffTimeHeadsProperty);
        set => SetValue(OffTimeHeadsProperty, value);
    }

    /// <summary>#87: the feedback layers take the colours of <see cref="FeedbackPalette"/> (Perfect, Early, Late, Missed) and follow a
    /// change of the palette.</summary>
    public static readonly StyledProperty<bool> UsesFeedbackPaletteProperty =
        AvaloniaProperty.Register<NotationView, bool>(nameof(UsesFeedbackPalette));

    public bool UsesFeedbackPalette
    {
        get => GetValue(UsesFeedbackPaletteProperty);
        set => SetValue(UsesFeedbackPaletteProperty, value);
    }

    private void TakeFeedbackPalette()
    {
        if (UsesFeedbackPalette && !ReferenceEquals(FeedbackColors, FeedbackPalette.Current))
            FeedbackColors = FeedbackPalette.Current;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        FeedbackPalette.Changed += TakeFeedbackPalette;
        TakeFeedbackPalette();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FeedbackPalette.Changed -= TakeFeedbackPalette;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Wrong hits drawn as grey heads, in control coordinates (#29). The list may grow between two
    /// <see cref="FeedbackChanged"/> calls; to start again, set a new list.</summary>
    public IReadOnlyList<GhostMark>? GhostMarks { get; set; }

    /// <summary>Raised with the written measure index when a measure is clicked.</summary>
    public event EventHandler<int>? MeasureClicked;

    /// <summary>Raised when a notehead is clicked (takes precedence over <see cref="MeasureClicked"/>).</summary>
    public event EventHandler<NoteRef>? NoteClicked;

    /// <summary>True while a render is scheduled or running (used by the dev bridge to wait for a stable picture).</summary>
    public bool IsBusy => _debounce.IsEnabled || _rendersInFlight > 0 || _layerRendersInFlight > 0;

    /// <summary>Layout of the last render, scaled to control coordinates. Null until the first render finished.</summary>
    public NotationLayout? Layout { get; private set; }

    public event EventHandler? LayoutChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SongProperty || change.Property == ZoomProperty || change.Property == BarsPerRowProperty || change.Property == StickingProperty
            || change.Property == ModeProperty || change.Property == FeedbackColorsProperty)
            ScheduleRender();
        if (change.Property == UsesFeedbackPaletteProperty)
            TakeFeedbackPalette();
        if (change.Property == OffTimeHeadsProperty)
            FeedbackChanged();
        if (change.Property == JudgedHeadsProperty)
        {
            FeedbackHeads = JudgedHeads;
            FeedbackChanged();
        }
    }

    /// <summary>
    /// #226: <see cref="FeedbackHeads"/>, <see cref="OffTimeHeads"/> or <see cref="GhostMarks"/> changed: redraws the bars where
    /// something did (each bar keeps a signature of what it shows).
    /// </summary>
    public void FeedbackChanged()
    {
        if (Layout is null)
            return;
        var ghosts = GhostMarks;
        if (!ReferenceEquals(ghosts, _ghostSource) || ghosts is null || ghosts.Count < _ghostsAssigned)
        {
            foreach (var patch in _patches.Values)
                if (patch.Ghosts.Count > 0)
                {
                    patch.Ghosts.Clear();
                    patch.InvalidateVisual();
                }
            (_ghostSource, _ghostsAssigned) = (ghosts, 0);
        }
        for (; ghosts is not null && _ghostsAssigned < ghosts.Count; _ghostsAssigned++)
        {
            var ghost = ghosts[_ghostsAssigned];
            var patch = PatchOf(ghost.MeasureIndex);
            patch.Ghosts.Add(ghost);
            patch.InvalidateVisual();
        }
        foreach (var (measure, notes) in _notesByMeasure)
        {
            _patches.TryGetValue(measure, out var patch);
            var (signature, any) = Signature(notes);
            if (patch is null)
            {
                if (!any)
                    continue;
                patch = PatchOf(measure);
            }
            if (patch.Signature != signature)
            {
                patch.Signature = signature;
                patch.InvalidateVisual();
            }
        }
    }

    // What a bar's heads show: their layers and timing marks (in the order of the layout), and whether any is judged.
    private (long Signature, bool Any) Signature(List<NoteLayout> notes)
    {
        var (heads, offTime) = (FeedbackHeads, OffTimeHeads);
        var signature = 17L;
        var any = false;
        foreach (var n in notes)
        {
            var layer = heads is not null && heads.TryGetValue(n.Note, out var l) ? l + 1 : 0;
            var off = offTime is not null && offTime.TryGetValue(n.Note, out var early) ? (early ? 1 : 2) : 0;
            any |= layer != 0;
            signature = unchecked(signature * 31 + layer * 3 + off);
        }
        return (signature, any);
    }

    private FeedbackPatch PatchOf(int measure)
    {
        if (_patches.TryGetValue(measure, out var patch))
            return patch;
        patch = new FeedbackPatch(this, measure) { IsHitTestVisible = false };
        _patches[measure] = patch;
        VisualChildren.Insert(0, patch); // under the symbols
        InvalidateArrange();
        return patch;
    }

    private void RemovePatches()
    {
        foreach (var patch in _patches.Values)
            VisualChildren.Remove(patch);
        _patches.Clear();
        (_ghostSource, _ghostsAssigned) = (null, 0);
    }

    private void InvalidatePatches()
    {
        foreach (var patch in _patches.Values)
            patch.InvalidateVisual();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The layers lie over the whole page and draw in its coordinates.
        foreach (var child in VisualChildren)
            if (child is Avalonia.Layout.Layoutable layer)
                layer.Arrange(new Rect(finalSize));
        return finalSize;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        if (Math.Abs(width - _renderedWidth) > 1)
        {
            _renderedWidth = width;
            ScheduleRender();
        }
        foreach (var child in VisualChildren)
            if (child is Avalonia.Layout.Layoutable layer)
                layer.Measure(availableSize);
        // A horizontal strip is as wide as its bars (the parent scrolls it).
        return new Size(Mode == NotationLayoutMode.Horizontal ? Layout?.Width ?? width : width, Layout?.Height ?? 0);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Paper, new Rect(Bounds.Size));
        foreach (var (rect, bitmap) in _tiles)
            context.DrawImage(bitmap, rect);
        DrawHighlight(context);
        DrawLoop(context);
        DrawWarnings(context);
        if (SelectedNote is { } selected
            && Layout?.Notes.FirstOrDefault(n => n.Note.MeasureIndex == selected.MeasureIndex && n.Note.Note == selected.Note) is { } head)
        {
            var r = new Rect(head.Head.X, head.Head.Y, head.Head.Width, head.Head.Height).Inflate(3);
            context.DrawRectangle(SelectionFill, SelectionPen, r, 4, 4);
        }
        // The judged heads (FeedbackPatch) and the symbols (SymbolLayer) are drawn by the layers over this.
    }

    // Symbols alphaTab cannot draw or place as drum notation needs (accents, hi-hat o/+, sticking), positioned by the Notation layer
    // (#92, #93). #225: their texts and shapes are made once per layout and theme, not at every render; #226: on a layer of their own,
    // which is drawn again only for a new layout or when the view moves far.
    private void DrawSymbols(DrawingContext context)
    {
        foreach (var symbol in Symbols())
        {
            if (!_drawn.Intersects(symbol.Bounds))
                continue;
            if (symbol.Text is { } text)
                context.DrawText(text, symbol.Bounds.TopLeft);
            else if (symbol.Geometry is { } geometry)
                context.DrawGeometry(null, symbol.Pen, geometry);
        }
    }

    // A symbol over the tiles, ready to draw: a text at the top left of its bounds, or a shape with its pen.
    private sealed record Symbol(Rect Bounds, FormattedText? Text, Geometry? Geometry, IPen? Pen);

    private (NotationLayout? Layout, bool Dark, List<Symbol> Symbols) _symbols = (null, false, []);

    private List<Symbol> Symbols()
    {
        if (Layout is not { } layout)
            return [];
        if (ReferenceEquals(_symbols.Layout, layout) && _symbols.Dark == IsDark)
            return _symbols.Symbols;
        var ink = Ink;
        var symbols = new List<Symbol>(layout.Annotations.Count);
        foreach (var a in layout.Annotations)
        {
            if (a.Kind == AnnotationKind.Accent)
            {
                var (geometry, pen) = Accent(a, ink);
                symbols.Add(new Symbol(new Rect(a.X - a.Size, a.Y - a.Size, 2 * a.Size, 2 * a.Size), null, geometry, pen));
                continue;
            }
            var text = new FormattedText(a.Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                a.Kind == AnnotationKind.Sticking ? StickingFace : SymbolFace, a.Size, ink);
            symbols.Add(new Symbol(new Rect(a.X - text.Width / 2, a.Y - text.Height / 2, text.Width, text.Height), text, null, null));
        }
        _symbols = (layout, IsDark, symbols);
        return symbols;
    }

    // Judged heads are copied from the layer of their colour over the page: same glyph and position, so the whole head is coloured
    // (x, circled x, ghost); stems and staff lines inside the rectangle are identical in both renders (#29, spike #93). #226: one bar.
    private void DrawPatch(DrawingContext context, int measure, FeedbackPatch patch)
    {
        if (FeedbackHeads is { Count: > 0 } heads && _notesByMeasure.TryGetValue(measure, out var notes))
            foreach (var n in notes)
            {
                var dest = new Rect(n.Head.X, n.Head.Y, n.Head.Width, n.Head.Height).Inflate(1.5);
                if (!heads.TryGetValue(n.Note, out var layer) || layer < 0 || layer >= _layers.Count
                    || TileAt(_layers[layer], dest.Center) is not { Bitmap: not null } tile)
                    continue;
                dest = dest.Intersect(tile.Rect);
                var scale = tile.Bitmap.Size.Width / tile.Rect.Width;
                var source = new Rect((dest.X - tile.Rect.X) * scale, (dest.Y - tile.Rect.Y) * scale, dest.Width * scale, dest.Height * scale);
                context.FillRectangle(Paper, dest);
                context.DrawImage(tile.Bitmap, source, dest);
                // #87: Early and Late differ by more than colour: a ◀ before an early head, a ▶ after a late one.
                // Only judged notes have a timing (#128: the import review's highlight layers are no ratings).
                // #213: a note missed by a hit too far off shows which way it was off, like an early or late hit.
                if (!UsesFeedbackPalette || FeedbackColors is not { Count: > LateLayer } colours)
                    continue;
                if (layer is EarlyLayer or LateLayer)
                    DrawTimingMarker(context, n, layer == EarlyLayer, colours[layer]);
                else if (layer == MissedLayer && OffTimeHeads?.TryGetValue(n.Note, out var early) == true)
                    DrawTimingMarker(context, n, early, colours[early ? EarlyLayer : LateLayer]);
            }
        var ghost = IsDark ? DarkGhost : LightGhost;
        foreach (var g in patch.Ghosts)
            context.DrawEllipse(ghost, null, new Point(g.X, g.Y), g.HalfSpace * 1.25, g.HalfSpace * 0.9);
    }

    private static (Rect Rect, Bitmap Bitmap)? TileAt(List<(Rect Rect, Bitmap Bitmap)> tiles, Point point)
    {
        foreach (var tile in tiles)
            if (tile.Rect.Contains(point))
                return tile;
        return null;
    }

    private const int EarlyLayer = 1;
    private const int LateLayer = 2;
    private const int MissedLayer = 3;

    // #225: the markers' shapes (per head and direction, for the layout) and brushes are made once, not at every render.
    private readonly Dictionary<(NoteRef Note, bool Early), Geometry> _markers = [];
    private NotationLayout? _markersLayout;
    private readonly Dictionary<Color, IBrush> _markerBrushes = [];

    // A small filled triangle beside the head, pointing the way the hit was off (◀ early, ▶ late).
    private void DrawTimingMarker(DrawingContext context, NoteLayout note, bool early, Color colour)
    {
        if (!ReferenceEquals(_markersLayout, Layout))
        {
            _markers.Clear();
            _markersLayout = Layout;
        }
        if (!_markers.TryGetValue((note.Note, early), out var geometry))
            _markers[(note.Note, early)] = geometry = TimingMarker(new Rect(note.Head.X, note.Head.Y, note.Head.Width, note.Head.Height), early);
        if (!_markerBrushes.TryGetValue(colour, out var brush))
            _markerBrushes[colour] = brush = new ImmutableSolidColorBrush(colour);
        context.DrawGeometry(brush, null, geometry);
    }

    private static StreamGeometry TimingMarker(Rect head, bool early)
    {
        var h = Math.Clamp(head.Height * 1.05, 6, 14);
        var w = h * 0.75;
        var cy = head.Y + head.Height / 2;
        var gap = Math.Max(1.5, head.Height * 0.15);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            if (early)
            {
                var right = head.X - gap;
                g.BeginFigure(new Point(right - w, cy), true);
                g.LineTo(new Point(right, cy - h / 2));
                g.LineTo(new Point(right, cy + h / 2));
            }
            else
            {
                var left = head.Right + gap;
                g.BeginFigure(new Point(left + w, cy), true);
                g.LineTo(new Point(left, cy - h / 2));
                g.LineTo(new Point(left, cy + h / 2));
            }
            g.EndFigure(true);
        }
        return geometry;
    }

    /// <summary>The written measure at a point (with the room above and below its staff), or null.</summary>
    public int? MeasureAt(Point p) =>
        Layout?.Measures.FirstOrDefault(m => p.X >= m.Bounds.X && p.X < m.Bounds.Right && p.Y >= m.Bounds.Y - 30 && p.Y < m.Bounds.Bottom + 30)?.MeasureIndex;

    /// <summary>The notehead at a point (with a little tolerance), for tooltips.</summary>
    public NoteRef? NoteAt(Point p) =>
        Layout?.Notes.FirstOrDefault(n => new Rect(n.Head.X, n.Head.Y, n.Head.Width, n.Head.Height).Inflate(3).Contains(p))?.Note;

    // The loop (#41): a band with a line on top over its bars and A / B at its ends, as in mockup 01.
    private void DrawLoop(DrawingContext context)
    {
        if (LoopMeasures is not { Count: > 0 } loop || Layout is not { } layout)
            return;
        var bars = loop.Distinct().Select(i => layout.Measures.FirstOrDefault(m => m.MeasureIndex == i)).OfType<MeasureLayout>().ToList();
        foreach (var measure in bars)
        {
            var b = measure.Bounds;
            // The bounds hold the room above the staff; systems are close together, so the band stays inside them.
            context.FillRectangle(HighlightFill, new Rect(b.X, b.Y - 4, b.Width, b.Height + 8));
            context.DrawLine(HighlightLine, new Point(b.X, b.Y - 4), new Point(b.Right, b.Y - 4));
        }
        if (layout.Measures.FirstOrDefault(m => m.MeasureIndex == loop[0]) is { } first)
            DrawLoopLetter(context, "A", first.Bounds.X + 4, first.Bounds.Y - 1, alignRight: false);
        if (layout.Measures.FirstOrDefault(m => m.MeasureIndex == loop[^1]) is { } last)
            DrawLoopLetter(context, "B", last.Bounds.Right - 4, last.Bounds.Y - 1, alignRight: true);
    }

    // Bars with notes that may not be playable (#127): an orange band like the loop's, and a warning sign at its top right.
    private void DrawWarnings(DrawingContext context)
    {
        if (WarningMeasures is not { Count: > 0 } warnings || Layout is not { } layout)
            return;
        foreach (var measure in layout.Measures.Where(m => warnings.Contains(m.MeasureIndex)))
        {
            var b = measure.Bounds;
            context.FillRectangle(WarningFill, new Rect(b.X, b.Y - 4, b.Width, b.Height + 8));
            context.DrawLine(WarningLine, new Point(b.X, b.Y - 4), new Point(b.Right, b.Y - 4));
            var sign = new FormattedText("⚠", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LoopFace, 13, WarningInk);
            context.DrawText(sign, new Point(b.Right - sign.Width - 4, b.Y - 2));
        }
    }

    private static void DrawLoopLetter(DrawingContext context, string letter, double x, double y, bool alignRight)
    {
        var text = new FormattedText(letter, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LoopFace, 11, LoopInk);
        context.DrawText(text, new Point(alignRight ? x - text.Width : x, y));
    }

    // The bar being edited: a light band with a line on top, as in the editor mockup.
    private void DrawHighlight(DrawingContext context)
    {
        if (Layout?.Measures.FirstOrDefault(m => m.MeasureIndex == HighlightMeasure) is not { } measure)
            return;
        var b = measure.Bounds;
        var (top, bottom) = Mode == NotationLayoutMode.Horizontal ? (4.0, Bounds.Height - 4) : (b.Y - 24, b.Bottom + 24);
        context.FillRectangle(HighlightFill, new Rect(b.X, top, b.Width, bottom - top));
        context.DrawLine(HighlightLine, new Point(b.X, top), new Point(b.Right, top));
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        if (Layout?.Notes.FirstOrDefault(n => new Rect(n.Head.X, n.Head.Y, n.Head.Width, n.Head.Height).Inflate(3).Contains(p)) is { } note)
        {
            NoteClicked?.Invoke(this, note.Note);
            e.Handled = true;
            return;
        }
        if (Layout?.Measures.FirstOrDefault(m => p.X >= m.Bounds.X && p.X < m.Bounds.Right && p.Y >= m.Bounds.Y - 30 && p.Y < m.Bounds.Bottom + 30) is { } hit)
        {
            MeasureClicked?.Invoke(this, hit.MeasureIndex);
            e.Handled = true;
        }
    }

    /// <summary>The accent "&gt;" as in engraving fonts: about 1.3 spaces wide and 0.8 high (Size = one staff space).</summary>
    private static (Geometry Geometry, IPen Pen) Accent(NotationAnnotation a, IBrush ink)
    {
        double s = a.Size, w = 0.65 * s, h = 0.4 * s;
        var geometry = new PolylineGeometry([new Point(a.X - w, a.Y - h), new Point(a.X + w, a.Y), new Point(a.X - w, a.Y + h)], false);
        return (geometry, new ImmutablePen(ink.ToImmutable(), 0.16 * s, lineJoin: PenLineJoin.Miter));
    }

    private void ScheduleRender()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private void StartRender()
    {
        var song = Song;
        if (song is null || _renderedWidth <= 0)
            return;
        var version = ++_renderVersion;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        // Render at device pixels for sharp output on high-DPI screens; scale back to control coordinates below.
        var options = new NotationOptions(_renderedWidth * scaling, Zoom * scaling, BarsPerRow > 0 ? BarsPerRow : null, Mode, Sticking, IsDark);
        _rendersInFlight++;
        Task.Run(() => NotationRenderer.Render(song, options)).ContinueWith(t =>
        {
            _rendersInFlight--;
            if (t.IsFaulted || version != _renderVersion)
                return;
            Apply(t.Result, scaling);
            if (FeedbackColors is { Count: > 0 } colours)
                RenderLayers(song, options, colours, scaling, version);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // The live-feedback layers render after the page (they are only needed once a note is judged), one page per colour.
    private void RenderLayers(Song song, NotationOptions options, IReadOnlyList<Color> colours, double scaling, int version)
    {
        _layerRendersInFlight++;
        Task.Run(() => colours.Select(c => NotationRenderer.Render(song, options with { HeadColor = new RgbColor(c.R, c.G, c.B) }).Partials).ToList())
            .ContinueWith(t =>
            {
                _layerRendersInFlight--;
                if (t.IsFaulted || version != _renderVersion)
                    return;
                DisposeLayers();
                _layers = t.Result.Select(partials => partials.Select(p => (Scale(p.Bounds, scaling), (Bitmap)ToBitmap(p))).ToList()).ToList();
                InvalidatePatches();
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void DisposeLayers()
    {
        foreach (var (_, bitmap) in _layers.SelectMany(l => l))
            bitmap.Dispose();
        _layers = [];
    }

    private void Apply(NotationLayout layout, double scaling)
    {
        DisposeLayers(); // drawn for the old layout; the new ones follow
        foreach (var (_, bitmap) in _tiles)
            bitmap.Dispose();
        _tiles = layout.Partials.Select(p => (Scale(p.Bounds, scaling), (Bitmap)ToBitmap(p))).ToList();
        Layout = layout with
        {
            Width = layout.Width / scaling,
            Height = layout.Height / scaling,
            Partials = [],
            Measures = layout.Measures.Select(m => m with { Bounds = Scale(m.Bounds, scaling).ToLayoutRect() }).ToList(),
            Beats = layout.Beats.Select(b => b with { X = b.X / scaling, Staff = Scale(b.Staff, scaling).ToLayoutRect() }).ToList(),
            Notes = layout.Notes.Select(n => n with { Head = Scale(n.Head, scaling).ToLayoutRect(), StemEnd = n.StemEnd / scaling }).ToList(),
            Annotations = layout.Annotations.Select(a => a with { X = a.X / scaling, Y = a.Y / scaling, Size = a.Size / scaling }).ToList(),
        };
        RemovePatches();
        _notesByMeasure = Layout.Notes.GroupBy(n => n.Note.MeasureIndex).ToDictionary(g => g.Key, g => g.ToList());
        if (FeedbackColors is { Count: > 0 })
            foreach (var measure in _notesByMeasure.Keys)
                PatchOf(measure); // made now, not at the first hit of each bar
        FeedbackChanged();
        InvalidateMeasure();
        InvalidateVisual();
        _symbolLayer.InvalidateVisual();
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Rect Scale(LayoutRect r, double scaling) => new(r.X / scaling, r.Y / scaling, r.Width / scaling, r.Height / scaling);

    private static WriteableBitmap ToBitmap(RenderedPartial partial)
    {
        var bitmap = new WriteableBitmap(new PixelSize(partial.PixelWidth, partial.PixelHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = bitmap.Lock();
        var rowBytes = partial.PixelWidth * 4;
        for (var row = 0; row < partial.PixelHeight; row++)
            Marshal.Copy(partial.Bgra, row * rowBytes, buffer.Address + row * buffer.RowBytes, rowBytes);
        return bitmap;
    }
}

/// <summary>A wrong hit on the page: a grey head at its time and instrument line (#29), in its written bar (#226: drawn with it).</summary>
public readonly record struct GhostMark(double X, double Y, double HalfSpace, int MeasureIndex);

internal static class RectExtensions
{
    public static LayoutRect ToLayoutRect(this Rect r) => new(r.X, r.Y, r.Width, r.Height);
}
