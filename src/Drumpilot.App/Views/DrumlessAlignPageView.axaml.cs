using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

/// <summary>#169: the drumless file against the recording; the playhead follows what is heard, a click on a waveform plays from there.</summary>
public partial class DrumlessAlignPageView : UserControl
{
    private readonly DispatcherTimer _frames;

    public DrumlessAlignPageView()
    {
        InitializeComponent();
        _frames = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => (DataContext as DrumlessAlignPageViewModel)?.UpdatePlayhead());
        RecordingWave.Clicked += (_, ms) => (DataContext as DrumlessAlignPageViewModel)?.JumpTo(ms);
        DrumlessWave.Clicked += (_, ms) => (DataContext as DrumlessAlignPageViewModel)?.JumpTo(ms);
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
}
