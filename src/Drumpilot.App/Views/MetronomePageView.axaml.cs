using Avalonia.Controls;
using Avalonia.Threading;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

public partial class MetronomePageView : UserControl
{
    // The beats light up with what is heard (#148), about 30 times a second while the page is shown.
    private readonly DispatcherTimer _timer = new(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => { });

    public MetronomePageView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => (DataContext as MetronomePageViewModel)?.Update();
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }
}
