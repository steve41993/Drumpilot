using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Drumpilot.App.Controls;
using Drumpilot.Core.Music;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;
using Drumpilot.Notation;

namespace Drumpilot.App.Views;

/// <summary>
/// The play view's display loop (#22): every frame it reads the heard song position from the audio clock (the UI never
/// measures time itself, ADR-0005), moves the cursor and flips the page when the cursor enters the last visible system.
/// </summary>
public partial class PlayPageView : UserControl
{
    private const double PageMargin = 40; // room above a system for accents and sticking
    private bool _attached;
    // #226: the frame loop of the current attach. A detach and attach before the old loop's next frame would otherwise leave two
    // loops running, each doing every frame's work again.
    private int _frameLoop;
    private int _topRow;

    /// <summary>Frames the play view has updated (the dev bridge reports them per second).</summary>
    internal static long FrameCount;
    private int _lastPlayed = -1;
    private int _feedbackVersion = -1;
    private NoteRef? _tipNote;
    private int? _dragFrom;
    private int? _dragTo;
    private Point _dragStart;
    private bool _dragging;

    public PlayPageView()
    {
        InitializeComponent();
        Focusable = true; // the tempo box hands the keys back here (#116)
        Notation.LayoutChanged += (_, _) => _feedbackVersion = -1; // the heads moved: place the marks again
        Notation.PointerMoved += (_, e) =>
        {
            ShowTip(Notation.NoteAt(e.GetPosition(Notation)));
            DragLoop(e);
        };
        // Dragging over bars loops them (#41); the notation marks the bars while dragging, the loop is set on release.
        Notation.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var p = e.GetPosition(Notation);
            _dragFrom = e.GetCurrentPoint(Notation).Properties.IsLeftButtonPressed && DataContext is PlayPageViewModel { IsPractice: true } ? Notation.MeasureAt(p) : null;
            (_dragStart, _dragTo, _dragging) = (p, _dragFrom, false);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Notation.PointerReleased += (_, _) =>
        {
            if (_dragging && _dragFrom is { } from && _dragTo is { } to && DataContext is PlayPageViewModel vm)
                vm.LoopWrittenBars(from, to);
            else if (!_dragging && _dragFrom is { } bar && DataContext is PlayPageViewModel clicked)
                clicked.JumpToWrittenBar(bar); // a click without dragging: go to that bar (#153)
            (_dragFrom, _dragging) = (null, false);
        };
        Notation.PointerExited += (_, _) => ShowTip(null);
        // The summary's charts are as wide as their card (#155): the room is reported to the summary, which draws them for it.
        SummaryChartHost.SizeChanged += (_, e) => (SummaryChartHost.DataContext as RunSummaryViewModel)?.SetChartWidth(e.NewSize.Width);
        SummaryChartHost.DataContextChanged += (_, _) =>
        {
            if (SummaryChartHost.Bounds.Width > 0)
                (SummaryChartHost.DataContext as RunSummaryViewModel)?.SetChartWidth(SummaryChartHost.Bounds.Width);
        };
        PageScroll.SizeChanged += (_, _) => UpdateScrollRoom();
        // #173: below this width the counters do not fit between the title and the modes; they get a row of their own.
        PlayHeader.SizeChanged += (_, e) => PlayHeader.Classes.Set("narrow", e.NewSize.Width < CountersBesideFrom);
        // #173: in a narrow summary the side cards give way, so the timing charts keep a usable width.
        SummaryGrid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < CountersBesideFrom;
            SummaryGrid.Classes.Set("narrowSummary", narrow);
            SummaryGrid.ColumnDefinitions[0].Width = new GridLength(narrow ? 260 : 330);
            SummaryGrid.ColumnDefinitions[4].Width = new GridLength(narrow ? 330 : 400);
        };
    }

    /// <summary>The header width from which the counters sit between the title and the modes (#173).</summary>
    private const double CountersBesideFrom = 1180;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _topRow = 0;
        // Perform (#40): Space stops only while it is held; its release (anywhere in the window) cancels the hold.
        TopLevel.GetTopLevel(this)?.AddHandler(KeyUpEvent, OnKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        RequestFrame(++_frameLoop);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        TopLevel.GetTopLevel(this)?.RemoveHandler(KeyUpEvent, OnKeyUp);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnKeyUp(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Space && DataContext is PlayPageViewModel vm) // also ends the swallowed repeats of a hold (#151)
            vm.ReleaseHold();
    }

    // The tempo box (#116): Enter applies and hands the keys back to the play view (Space plays), Esc restores, ↑ / ↓ step by 1.
    private void BpmBoxKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (DataContext is not PlayPageViewModel vm)
            return;
        switch (e.Key)
        {
            case Avalonia.Input.Key.Enter:
                vm.CommitBpmText();
                Focus(); // the view itself, so Space is a shortcut again
                break;
            case Avalonia.Input.Key.Escape:
                vm.BpmText = vm.Bpm.ToString(System.Globalization.CultureInfo.CurrentCulture);
                Focus(); // the view itself, so Space is a shortcut again
                break;
            case Avalonia.Input.Key.Up or Avalonia.Input.Key.Down:
                vm.CommitBpmText();
                vm.ChangeTempo(e.Key == Avalonia.Input.Key.Up ? 1 : -1);
                BpmBox.SelectAll();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void BpmBoxLostFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => (DataContext as PlayPageViewModel)?.CommitBpmText();

    private void RequestFrame(int loop) => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => OnFrame(loop));

    private void OnFrame(int loop)
    {
        if (!_attached || loop != _frameLoop)
            return;
        FrameCount++;
        Update();
        RequestFrame(loop);
    }

    private void Update()
    {
        if (DataContext is not PlayPageViewModel { Song: { } song, Timeline: { } timeline } vm || Notation.Layout is not { } layout)
        {
            PlayCursor.IsVisible = false;
            return;
        }
        var playback = vm.CursorPosition;
        vm.UpdateFrame(playback, vm.IsPlaying);
        if (vm.Feedback.Version != _feedbackVersion)
            ShowFeedback(vm, layout, timeline, song);
        // Averaged over a beat: an even pace, no change of speed at every note (owner feedback on #45).
        if (NotationCursor.LocateSmooth(layout, timeline, song, Math.Max(0, playback.Tick), Ticks.PerQuarter, vm.SmoothFromTick) is not { } position)
        {
            PlayCursor.IsVisible = false;
            return;
        }
        ShowStrength(vm, layout, timeline, song, position);
        Canvas.SetLeft(PlayCursor, position.X - PlayCursor.Width / 2);
        Canvas.SetTop(PlayCursor, position.Staff.Y - 12);
        PlayCursor.Height = position.Staff.Height + 24;
        PlayCursor.IsVisible = true;
        // While stopped the page only follows bar changes (←/→, Home), so it can be scrolled by hand.
        if (vm.IsScrollMode)
            ScrollTo(position); // every frame: the staff moves under the play line
        else if (vm.IsPlaying || position.PlayedIndex != _lastPlayed)
            FlipPage(layout, position);
        if (timeline.TotalTicks > 0)
            Canvas.SetLeft(TimelineMarker, TimelineStrip.Bounds.Width * Math.Clamp(playback.Tick / timeline.TotalTicks, 0, 1) - 1.5);
        _lastPlayed = position.PlayedIndex;
    }

    // The wrong hits placed so far (#225): for the layout, after the clearing, and how many of the list (it only grows in between).
    private List<GhostMark> _ghostMarks = [];
    private (NotationLayout? Layout, int Cleared, int Placed) _ghostsPlaced;

    // Judged heads take the colour of their rating; wrong hits are grey heads at their time on their instrument's line (#29).
    // #225: this runs at every hit, so it costs the same at the end of a long song as at its start: the heads are the feedback's own
    // dictionaries, kept up to date as the judgements come, and only the wrong hits added since the last time are placed.
    private void ShowFeedback(PlayPageViewModel vm, NotationLayout layout, Timeline timeline, Song song)
    {
        var feedback = vm.Feedback;
        _feedbackVersion = feedback.Version;
        Notation.FeedbackHeads = feedback.HeadRatings;
        Notation.OffTimeHeads = feedback.OffTimeNotes; // #213: ◀ / ▶ on a note missed by a hit too far off
        var wrongHits = feedback.WrongHits;
        if (!ReferenceEquals(_ghostsPlaced.Layout, layout) || _ghostsPlaced.Cleared != feedback.WrongHitsCleared || _ghostsPlaced.Placed > wrongHits.Count)
        {
            _ghostMarks = []; // a new list: the view places them again from the start (#226)
            _ghostsPlaced = (layout, feedback.WrongHitsCleared, 0);
        }
        for (var i = _ghostsPlaced.Placed; i < wrongHits.Count; i++)
        {
            var wrong = wrongHits[i];
            if (NotationCursor.Locate(layout, timeline, song, wrong.Tick) is not { } at || MeasureOf(layout, at.MeasureIndex) is not { HalfSpace: > 0 } measure)
                continue;
            _ghostMarks.Add(new GhostMark(at.X, measure.StaffY(StaffLineOf(wrong.Instrument)), measure.HalfSpace, measure.MeasureIndex));
        }
        _ghostsPlaced.Placed = wrongHits.Count;
        Notation.GhostMarks = _ghostMarks;
        Notation.FeedbackChanged(); // #226: redraws only the bars that changed
    }

    private static MeasureLayout? MeasureOf(NotationLayout layout, int measureIndex)
    {
        foreach (var m in layout.Measures)
            if (m.MeasureIndex == measureIndex)
                return m;
        return null;
    }

    private (int Version, int Free, int Row, double ScrollX, bool Dark) _strengthShown = (-1, -1, -1, double.NaN, false);

    /// <summary>Room between the end of the row (or the view's right edge) and the bars.</summary>
    private const double StrengthGap = 5;

    // #162: the hits of the row being played, one bar per staff line (the latest hit there), at the row's right end; in the scrolling
    // strip at the right edge of the view, for the hits in sight. #204: each bar falls back from its hit until it is gone, so they are
    // recomputed every frame while one is still falling, else only when the hits, the row or the scroll position change. #206: this runs
    // every frame, so the rows of a layout are found once, and nothing is computed (or allocated) while no bar is falling.
    private void ShowStrength(PlayPageViewModel vm, NotationLayout layout, Timeline timeline, Song song, CursorPosition position)
    {
        var rows = RowsOf(layout);
        var row = rows.RowOf.GetValueOrDefault(position.MeasureIndex, -1);
        var scrollX = vm.IsScrollMode ? Math.Round(PageScroll.Offset.X) : 0;
        var key = (vm.Feedback.Version, vm.Feedback.FreeVersion, row, scrollX, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);
        if (key == _strengthShown && Strength.Bars.Count == 0)
            return;
        _strengthShown = key;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        bool Falling(long at) => System.Diagnostics.Stopwatch.GetElapsedTime(at, now) < StrengthLane.FallTime;
        var strokes = vm.Feedback.Strokes;
        var freeHits = vm.Feedback.FreeHits;
        if (row < 0 || !(strokes.Count > 0 && Falling(strokes[^1].At) || freeHits.Count > 0 && Falling(freeHits[^1].At)))
        {
            Strength.Bars = [];
            return;
        }
        var inRow = rows.Measures[row];
        // The strip has room before its first bar (UpdateScrollRoom): the view shows the notation from the offset minus that room.
        var room = (PageScroll.Content as Panel)?.Margin.Left ?? 0;
        var (from, until) = vm.IsScrollMode ? (scrollX - room, scrollX - room + PageScroll.Viewport.Width) : (double.NegativeInfinity, double.PositiveInfinity);
        // Page mode: right of the row's last bar, inside the page; scrolling: inside the view's right edge.
        var left = vm.IsScrollMode
            ? until - StrengthLane.MaxLength - StrengthGap
            : Math.Min(rows.Right[row] + StrengthGap, Notation.Bounds.Width - StrengthLane.MaxLength - 2);
        var colours = Notation.FeedbackColors ?? FeedbackPalette.Current;
        var wrong = Application.Current?.FindResource(ActualThemeVariant, "WrongBrush") is ISolidColorBrush w ? w.Color : Colors.Gray;
        var bars = _strengthLines;
        bars.Clear();
        void Show(double y, int velocity, long at, Color colour)
        {
            if (!bars.TryGetValue(Math.Round(y, 1), out var shown) || shown.At <= at) // the latest hit on the line
                bars[Math.Round(y, 1)] = (at, new StrengthBar(left, y, StrengthLane.LengthAfter(velocity, System.Diagnostics.Stopwatch.GetElapsedTime(at, now)), colour));
        }
        // #205: hits while nothing is judged show on the current row, at their pad's line, in the accent colour (not rated).
        if (Array.Find(inRow, m => m.HalfSpace > 0) is { } first)
        {
            var accent = Application.Current?.FindResource(ActualThemeVariant, "AccentBrush") is ISolidColorBrush a ? a.Color : Colors.SteelBlue;
            for (var i = freeHits.Count - 1; i >= 0 && Falling(freeHits[i].At); i--) // newest first, as far as one still falls
            {
                var hit = freeHits[i];
                Show(first.StaffY(StaffLineOf(hit.Instrument)), hit.Velocity, hit.At, hit.Instrument is null ? wrong : accent);
            }
        }
        // #226: a stroke's place is found once (a roll keeps dozens falling, and this runs every frame).
        if (!ReferenceEquals(_strokePlacesLayout, layout) || _strokePlaces.Count > MaxStrokePlaces)
        {
            _strokePlaces.Clear();
            _strokePlacesLayout = layout;
        }
        for (var i = strokes.Count - 1; i >= 0 && Falling(strokes[i].At); i--)
        {
            var stroke = strokes[i];
            if (!_strokePlaces.TryGetValue(stroke, out var place))
                _strokePlaces[stroke] = place = StrokePlace(layout, timeline, song, rows, stroke);
            if (place.Row != row || place.X < from || place.X > until)
                continue;
            var colour = stroke.Rating switch
            {
                Rating.Perfect or Rating.Early or Rating.Late when (int)stroke.Rating < colours.Count => colours[(int)stroke.Rating],
                _ => wrong,
            };
            Show(place.Y, stroke.Velocity, stroke.At, colour);
        }
        var shownBars = new List<StrengthBar>(bars.Count);
        foreach (var (_, bar) in bars.Values)
            if (bar.Length > 0) // the latest hit per line, if it has not fallen back yet
                shownBars.Add(bar);
        Strength.Bars = shownBars;
    }

    private readonly Dictionary<double, (long At, StrengthBar Bar)> _strengthLines = [];

    // Where the strokes' bars sit (#226): row (−1: not on the page), x of the bar and y of the pad's staff line, for one layout.
    private readonly Dictionary<PlayedStroke, (int Row, double X, double Y)> _strokePlaces = [];
    private NotationLayout? _strokePlacesLayout;
    private const int MaxStrokePlaces = 1024;

    private static (int Row, double X, double Y) StrokePlace(NotationLayout layout, Timeline timeline, Song song, LayoutRows rows, PlayedStroke stroke) =>
        NotationCursor.Locate(layout, timeline, song, stroke.Tick) is { } at && rows.RowOf.TryGetValue(at.MeasureIndex, out var row)
            && MeasureOf(layout, at.MeasureIndex) is { HalfSpace: > 0 } measure
            ? (row, at.X, measure.StaffY(StaffLineOf(stroke.Instrument)))
            : (-1, 0, 0);

    // The staff line of a pad's plain note (#226: once per instrument); a pad the mapping does not know sits on the middle line, as
    // its wrong-hit head does.
    private static readonly Dictionary<DrumInstrument, int> StaffLines = [];

    private static int StaffLineOf(DrumInstrument? instrument)
    {
        if (instrument is not { } known)
            return 4;
        if (!StaffLines.TryGetValue(known, out var line))
        {
            var kit = DrumKitLayout.Weinberg;
            StaffLines[known] = line = kit.Glyphs[kit.ArticulationIndex(new Note(0, known))].StaffLine;
        }
        return line;
    }

    // The rows of a layout (#206, once per layout): each measure's row, the measures of each row and where each row ends; #225: also
    // where each row starts and ends on the page (with the margin), which the page flip needs at every frame.
    private sealed record LayoutRows(Dictionary<int, int> RowOf, MeasureLayout[][] Measures, double[] Right, double[] Y, double[] Tops, double[] Bottoms);

    private (NotationLayout Layout, LayoutRows Rows)? _rows;

    private LayoutRows RowsOf(NotationLayout layout)
    {
        if (_rows is { } cached && ReferenceEquals(cached.Layout, layout))
            return cached.Rows;
        var ys = layout.Measures.Select(m => m.Bounds.Y).Distinct().Order().ToList();
        var byRow = ys.Select(y => layout.Measures.Where(m => m.Bounds.Y == y).ToArray()).ToArray();
        var rowOf = new Dictionary<int, int>();
        foreach (var measure in layout.Measures)
            rowOf.TryAdd(measure.MeasureIndex, ys.IndexOf(measure.Bounds.Y)); // the first layout of a written measure, as before
        var rows = new LayoutRows(rowOf, byRow, [.. byRow.Select(r => r.Max(m => m.Bounds.Right))], [.. ys], [.. ys.Select(y => y - PageMargin)],
            [.. byRow.Select(r => r.Max(m => m.Bounds.Y + m.Bounds.Height) + PageMargin)]);
        _rows = (layout, rows);
        return rows;
    }

    /// <summary>The strength bars shown now (#162; the dev bridge reads them).</summary>
    public IReadOnlyList<StrengthBar> StrengthBars => Strength.Bars;

    private void DragLoop(Avalonia.Input.PointerEventArgs e)
    {
        if (_dragFrom is not { } from)
            return;
        var p = e.GetPosition(Notation);
        if (!_dragging && Math.Abs(p.X - _dragStart.X) + Math.Abs(p.Y - _dragStart.Y) < 8)
            return; // a click, not a drag
        _dragging = true;
        _dragTo = Notation.MeasureAt(p) ?? _dragTo;
        if (_dragTo is { } to)
            Notation.SetCurrentValue(NotationView.LoopMeasuresProperty, Enumerable.Range(Math.Min(from, to), Math.Abs(to - from) + 1).ToList());
    }

    // Hovering a judged note shows its rating, offset, instrument and position (decision 2026-10-30: no offset markers).
    private void ShowTip(NoteRef? note)
    {
        var tip = note is not null && DataContext is PlayPageViewModel vm ? vm.Feedback.TipFor(note) : null;
        if (Equals(note, _tipNote) && tip is not null == ToolTip.GetIsOpen(Notation))
            return;
        _tipNote = note;
        ToolTip.SetIsOpen(Notation, false);
        ToolTip.SetTip(Notation, tip);
        if (tip is not null)
            ToolTip.SetIsOpen(Notation, true);
    }

    // Scroll mode (#45): the play line stays at a third of the width, the staff scrolls under it.
    private void ScrollTo(CursorPosition position)
    {
        var x = Math.Max(0, position.X); // the room in front puts the play line a third into the view
        if (Math.Abs(PageScroll.Offset.X - x) > 0.5)
            PageScroll.Offset = new Vector(x, 0);
    }

    private const double PlayLineShare = 1.0 / 3;

    // Room before the first bar and after the last, so the play line stays put from the first note to the last.
    private void UpdateScrollRoom()
    {
        if (PageScroll.Content is Panel panel)
            panel.Margin = _vm?.IsScrollMode == true ? new Thickness(PageScroll.Bounds.Width * PlayLineShare, 0, PageScroll.Bounds.Width * (1 - PlayLineShare), 0) : default;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as PlayPageViewModel;
        if (_vm is not null)
            _vm.PropertyChanged += OnVmChanged;
        ApplyMode();
        BuildTimeline();
    }

    private PlayPageViewModel? _vm;

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayPageViewModel.IsScrollMode))
            ApplyMode();
        else if (e.PropertyName is nameof(PlayPageViewModel.Segments))
            BuildTimeline();
    }

    // Page: systems stacked, scrolled up and down. Scroll: one staff, centred, scrolled sideways by the frames.
    private void ApplyMode()
    {
        var scroll = _vm?.IsScrollMode == true;
        Notation.Mode = scroll ? NotationLayoutMode.Horizontal : NotationLayoutMode.Page;
        PageScroll.HorizontalScrollBarVisibility = scroll ? Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        PageScroll.VerticalScrollBarVisibility = scroll ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        if (PageScroll.Content is Panel panel)
            panel.VerticalAlignment = scroll ? Avalonia.Layout.VerticalAlignment.Center : Avalonia.Layout.VerticalAlignment.Stretch;
        UpdateScrollRoom();
        PageScroll.Offset = default;
        _topRow = 0;
        _lastPlayed = -1;
    }

    // The sections as coloured parts as wide as their bars; the same name has the same colour (mockup 02).
    private static readonly Color[] SectionColours =
        [Color.Parse("#5B9CF6"), Color.Parse("#22C55E"), Color.Parse("#F59E0B"), Color.Parse("#EC4899"), Color.Parse("#8B5CF6"), Color.Parse("#14B8A6")];

    private void BuildTimeline()
    {
        TimelineStrip.Children.Clear();
        TimelineStrip.ColumnDefinitions.Clear();
        foreach (var (segment, i) in (_vm?.Segments ?? []).Select((s, i) => (s, i)))
        {
            TimelineStrip.ColumnDefinitions.Add(new ColumnDefinition(segment.Bars, GridUnitType.Star));
            var colour = segment.Colour < 0 ? Colors.Gray : SectionColours[segment.Colour % SectionColours.Length];
            var part = new Border
            {
                Background = new SolidColorBrush(colour, segment.Colour < 0 ? 0.12 : 0.25),
                BorderBrush = new SolidColorBrush(colour, 0.5),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = new TextBlock
                {
                    Text = segment.Label, FontSize = 12, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            Grid.SetColumn(part, i);
            TimelineStrip.Children.Add(part);
        }
    }

    // Page mode: the systems (rows of measures) and where the page starts; see PageFlip. #225: this runs at every frame while playing,
    // so the rows come from the layout's cache.
    private void FlipPage(NotationLayout layout, CursorPosition position)
    {
        var rows = RowsOf(layout);
        if (rows.Y.Length == 0 || !rows.RowOf.TryGetValue(position.MeasureIndex, out var row))
            return;
        _topRow = Math.Clamp(_topRow, 0, rows.Y.Length - 1);
        var newTop = PageFlip.NextTop(rows.Tops, rows.Bottoms, PageScroll.Viewport.Height, _topRow, row, LoopRows(layout, rows.Y));
        if (newTop == _topRow && Math.Abs(PageScroll.Offset.Y - Math.Max(0, rows.Tops[_topRow])) < 1)
            return;
        _topRow = newTop;
        PageScroll.Offset = new Vector(0, Math.Max(0, rows.Tops[_topRow]));
    }

    private (NotationLayout Layout, LoopRange Loop, (int First, int Last)? Rows)? _loopRows;

    // The first and last row of the loop that plays (its written bars), or null; once per loop and layout (#225).
    private (int First, int Last)? LoopRows(NotationLayout layout, double[] rows)
    {
        if (_vm is not { IsPlaying: true, PlayingLoop: { } loop, Timeline: { } timeline })
            return null;
        if (_loopRows is { } cached && ReferenceEquals(cached.Layout, layout) && ReferenceEquals(cached.Loop, loop))
            return cached.Rows;
        var bars = timeline.Measures.Where(m => m.StartTick >= loop.FromTick && m.StartTick < loop.UntilTick).Select(m => m.WrittenIndex).ToHashSet();
        var loopRows = layout.Measures.Where(m => bars.Contains(m.MeasureIndex)).Select(m => Array.IndexOf(rows, m.Bounds.Y)).ToList();
        var result = loopRows.Count == 0 ? ((int, int)?)null : (loopRows.Min(), loopRows.Max());
        _loopRows = (layout, loop, result);
        return result;
    }
}
