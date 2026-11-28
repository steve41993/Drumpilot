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
    private int _topRow;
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
        RequestFrame();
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

    private void RequestFrame() => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => OnFrame());

    private void OnFrame()
    {
        if (!_attached)
            return;
        Update();
        RequestFrame();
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

    // Judged heads take the colour of their rating; wrong hits are grey heads at their time on their instrument's line (#29).
    private void ShowFeedback(PlayPageViewModel vm, NotationLayout layout, Timeline timeline, Song song)
    {
        _feedbackVersion = vm.Feedback.Version;
        Notation.FeedbackHeads = vm.Feedback.Notes.ToDictionary(n => n.Key, n => (int)n.Value.Rating);
        Notation.OffTimeHeads = OffTimeHeads.Of(vm.Feedback.Notes); // #213: ◀ / ▶ on a note missed by a hit too far off
        var kit = DrumKitLayout.Weinberg;
        var marks = new List<GhostMark>();
        foreach (var wrong in vm.Feedback.WrongHits)
        {
            if (NotationCursor.Locate(layout, timeline, song, wrong.Tick) is not { } at
                || layout.Measures.FirstOrDefault(m => m.MeasureIndex == at.MeasureIndex) is not { HalfSpace: > 0 } measure)
                continue;
            // A pad the mapping does not know sits on the middle line.
            var step = wrong.Instrument is { } instrument ? kit.Glyphs[kit.ArticulationIndex(new Note(0, instrument))].StaffLine : 4;
            marks.Add(new GhostMark(at.X, measure.StaffY(step), measure.HalfSpace));
        }
        Notation.GhostMarks = marks;
        Notation.InvalidateVisual();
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
        var kit = DrumKitLayout.Weinberg;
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
                Show(first.StaffY(hit.Instrument is { } pad ? kit.Glyphs[kit.ArticulationIndex(new Note(0, pad))].StaffLine : 4), hit.Velocity, hit.At,
                    hit.Instrument is null ? wrong : accent);
            }
        }
        for (var i = strokes.Count - 1; i >= 0 && Falling(strokes[i].At); i--)
        {
            var stroke = strokes[i];
            if (NotationCursor.Locate(layout, timeline, song, stroke.Tick) is not { } at || at.X < from || at.X > until
                || rows.RowOf.GetValueOrDefault(at.MeasureIndex, -1) != row || Array.Find(inRow, m => m.MeasureIndex == at.MeasureIndex) is not { HalfSpace: > 0 } measure)
                continue;
            // A pad the mapping does not know sits on the middle line, as its wrong-hit head does.
            var step = stroke.Instrument is { } instrument ? kit.Glyphs[kit.ArticulationIndex(new Note(0, instrument))].StaffLine : 4;
            var y = measure.StaffY(step);
            var colour = stroke.Rating switch
            {
                Rating.Perfect or Rating.Early or Rating.Late when (int)stroke.Rating < colours.Count => colours[(int)stroke.Rating],
                _ => wrong,
            };
            Show(y, stroke.Velocity, stroke.At, colour);
        }
        var shownBars = new List<StrengthBar>(bars.Count);
        foreach (var (_, bar) in bars.Values)
            if (bar.Length > 0) // the latest hit per line, if it has not fallen back yet
                shownBars.Add(bar);
        Strength.Bars = shownBars;
    }

    private readonly Dictionary<double, (long At, StrengthBar Bar)> _strengthLines = [];

    // The rows of a layout (#206, once per layout): each measure's row, the measures of each row and where each row ends.
    private sealed record LayoutRows(Dictionary<int, int> RowOf, MeasureLayout[][] Measures, double[] Right);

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
        var rows = new LayoutRows(rowOf, byRow, [.. byRow.Select(r => r.Max(m => m.Bounds.Right))]);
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

    // Page mode: the systems (rows of measures) and where the page starts; see PageFlip.
    private void FlipPage(NotationLayout layout, CursorPosition position)
    {
        var rows = layout.Measures.Select(m => m.Bounds.Y).Distinct().Order().ToList();
        if (rows.Count == 0 || layout.Measures.FirstOrDefault(m => m.MeasureIndex == position.MeasureIndex) is not { } measure)
            return;
        var row = rows.IndexOf(measure.Bounds.Y);
        var rowBottoms = rows.Select(y => layout.Measures.Where(m => m.Bounds.Y == y).Max(m => m.Bounds.Y + m.Bounds.Height) + PageMargin).ToList();
        _topRow = Math.Clamp(_topRow, 0, rows.Count - 1);
        var newTop = PageFlip.NextTop([.. rows.Select(y => y - PageMargin)], rowBottoms, PageScroll.Viewport.Height, _topRow, row, LoopRows(layout, rows));
        if (newTop == _topRow && Math.Abs(PageScroll.Offset.Y - Math.Max(0, rows[_topRow] - PageMargin)) < 1)
            return;
        _topRow = newTop;
        PageScroll.Offset = new Vector(0, Math.Max(0, rows[_topRow] - PageMargin));
    }

    // The first and last row of the loop that plays (its written bars), or null.
    private (int First, int Last)? LoopRows(NotationLayout layout, List<double> rows)
    {
        if (_vm is not { IsPlaying: true, PlayingLoop: { } loop, Timeline: { } timeline })
            return null;
        var bars = timeline.Measures.Where(m => m.StartTick >= loop.FromTick && m.StartTick < loop.UntilTick).Select(m => m.WrittenIndex).ToHashSet();
        var loopRows = layout.Measures.Where(m => bars.Contains(m.MeasureIndex)).Select(m => rows.IndexOf(m.Bounds.Y)).ToList();
        return loopRows.Count == 0 ? null : (loopRows.Min(), loopRows.Max());
    }
}
