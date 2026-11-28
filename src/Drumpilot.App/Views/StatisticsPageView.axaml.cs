using Avalonia.Controls;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

public partial class StatisticsPageView : UserControl
{
    public StatisticsPageView()
    {
        InitializeComponent();
        // The charts are as wide as their card (#154): the plot's room is reported to the view model, which draws them for it.
        ChartHost.SizeChanged += (_, e) => (DataContext as StatisticsPageViewModel)?.SetChartWidth(e.NewSize.Width);
        DataContextChanged += (_, _) =>
        {
            if (ChartHost.Bounds.Width > 0)
                (DataContext as StatisticsPageViewModel)?.SetChartWidth(ChartHost.Bounds.Width);
        };
    }
}
