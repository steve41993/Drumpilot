// Spike #4: alphaTab rendered inside Avalonia with a clock-driven cursor and simulated live feedback overlays.
// Run with --auto to log timings, save a screenshot after a few seconds and exit.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Themes.Fluent;

namespace PlayViewSpike;

internal static class Program
{
    public static bool Auto { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        Auto = args.Contains("--auto");
        AppBuilder.Configure<SpikeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class SpikeApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var status = new TextBlock { Margin = new Thickness(12, 8), FontSize = 16, FontWeight = FontWeight.SemiBold };
            var view = new ScoreView(status);
            var panel = new DockPanel { Background = Brushes.White };
            DockPanel.SetDock(status, Dock.Top);
            panel.Children.Add(status);
            panel.Children.Add(new ScrollViewer { Content = view });
            desktop.MainWindow = new Window { Title = "alphaTab in Avalonia – spike #4", Width = 1400, Height = 900, Content = panel };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
