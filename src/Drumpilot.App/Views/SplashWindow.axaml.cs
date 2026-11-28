using Avalonia.Controls;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;

namespace Drumpilot.App.Views;

/// <summary>The splash shown while Drumpilot starts (#170); the main window closes it when it opens.</summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = $"{Strings.AboutVersion} {AppInfo.VersionText}"; // #202: with the build id
        Status = Strings.SplashStarting;
    }

    /// <summary>What the start is doing.</summary>
    public string? Status
    {
        get => StatusText.Text;
        set => StatusText.Text = value;
    }
}
