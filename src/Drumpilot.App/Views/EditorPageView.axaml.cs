using Avalonia;
using Avalonia.Controls;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

public partial class EditorPageView : UserControl
{
    public EditorPageView()
    {
        InitializeComponent();
        // #189: below this width the secondary actions show only their icons, so the title box keeps room.
        SizeChanged += (_, e) => Classes.Set("narrowActions", e.NewSize.Width < 1250);
        StepGrid.StrokeStarted += (_, e) => ViewModel?.BeginStroke(e.Row, e.Step, e.Erase);
        StepGrid.StrokeContinued += (_, e) => ViewModel?.ContinueStroke(e.Row, e.Step);
        StepGrid.StrokeEnded += (_, _) => ViewModel?.EndStroke();
        StepGrid.BeatClicked += (_, beat) => ViewModel?.ToggleTripletBeat(beat);
        Preview.MeasureClicked += (_, index) => ViewModel?.GoToBar(index);
        Preview.NoteClicked += (_, note) => ViewModel?.SelectNote(note.MeasureIndex, note.Note.Instrument, note.Note.Offset);
        Preview.LayoutChanged += (_, _) => ScrollToBar();
        Preview.PropertyChanged += (_, e) =>
        {
            if (e.Property == Controls.NotationView.HighlightMeasureProperty)
                ScrollToBar();
        };
    }

    private EditorPageViewModel? ViewModel => DataContext as EditorPageViewModel;

    private bool _attached;

    // While the editor is shown, every frame updates the playing step from the audio clock (#23).
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        base.OnDetachedFromVisualTree(e);
    }

    private void RequestFrame() => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ =>
    {
        if (!_attached)
            return;
        if (ViewModel is { IsPlaying: true } vm)
            vm.UpdatePlayback();
        RequestFrame();
    });

    /// <summary>Keeps the edited bar visible in the preview strip.</summary>
    private void ScrollToBar()
    {
        if (Preview.Layout?.Measures.FirstOrDefault(m => m.MeasureIndex == Preview.HighlightMeasure) is not { } bar)
            return;
        var viewport = PreviewScroll.Viewport.Width;
        var x = PreviewScroll.Offset.X;
        if (bar.Bounds.X < x || bar.Bounds.Right > x + viewport)
            PreviewScroll.Offset = new Vector(Math.Max(0, bar.Bounds.X - 40), PreviewScroll.Offset.Y);
    }
}
