using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Drumpilot.App.ViewModels;
using Drumpilot.Notation;

namespace Drumpilot.App.Views;

public partial class AlignPageView : UserControl
{
    private readonly DispatcherTimer _frames;

    public AlignPageView()
    {
        InitializeComponent();
        // The playhead follows what is heard (30 times a second while playing).
        _frames = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Frame());
        Wave.BarDragged += (_, drag) => (DataContext as AlignPageViewModel)?.Pin(drag.Bar, drag.Ms);
        Wave.Clicked += (_, ms) => (DataContext as AlignPageViewModel)?.JumpTo(ms); // #140
        Notation.MeasureClicked += (_, measure) => (DataContext as AlignPageViewModel)?.JumpToBar(measure); // #145
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _frames.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _frames.Stop();
    }

    private void TapClicked(object? sender, RoutedEventArgs e) => (DataContext as AlignPageViewModel)?.Tap();

    private void Frame()
    {
        if (DataContext is not AlignPageViewModel vm)
            return;
        vm.UpdatePlayhead();
        ShowNotation(vm);
    }

    // #145: the notation shows the bars of the waveform; while playing the cursor is what is heard, a third into the view.
    private void ShowNotation(AlignPageViewModel vm)
    {
        if (Notation.Layout is not { } layout || vm.Notated.Measures.Count == 0)
            return;
        var song = vm.NotationSong;
        var heard = vm.HeardTick is { } tick ? NotationCursor.Locate(layout, vm.Notated, song, Math.Max(0, tick)) : null;
        Place(PlayCursor, heard, 4);
        Place(StartCursor, vm.CursorTick is { } start && heard is null ? NotationCursor.Locate(layout, vm.Notated, song, start) : null, 2);
        var x = heard is { } at ? at.X - NotationScroll.Bounds.Width / 3 : BarStart(layout, NotationCursor.Locate(layout, vm.Notated, song, Math.Max(0, vm.ViewTick)));
        x = Math.Max(0, x);
        if (Math.Abs(NotationScroll.Offset.X - x) > 0.5)
            NotationScroll.Offset = new Vector(x, 0);
    }

    // #146: the start of the bar, not its first note; the first bar from the very left (clef, tempo, section).
    private static double BarStart(NotationLayout layout, CursorPosition? position) =>
        position is null || position.PlayedIndex == 0 ? 0
            : (layout.Measures.FirstOrDefault(m => m.MeasureIndex == position.MeasureIndex)?.Bounds.X ?? position.X) - 8;

    private static void Place(Border cursor, CursorPosition? position, double width)
    {
        cursor.IsVisible = position is not null;
        if (position is not { } at)
            return;
        Canvas.SetLeft(cursor, at.X - width / 2);
        Canvas.SetTop(cursor, at.Staff.Y - 10);
        cursor.Height = at.Staff.Height + 20;
    }
}
