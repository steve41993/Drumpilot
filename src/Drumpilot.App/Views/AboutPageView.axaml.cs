using Avalonia.Controls;
using Avalonia.Interactivity;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

public partial class AboutPageView : UserControl
{
    public AboutPageView() => InitializeComponent();

    private async void OpenRepository(object? sender, RoutedEventArgs e) => await OpenAsync(AboutPageViewModel.RepositoryUrl);

    private async void OpenIssues(object? sender, RoutedEventArgs e) => await OpenAsync(AboutPageViewModel.RepositoryUrl + "/issues");

    private async void OpenPayPal(object? sender, RoutedEventArgs e) => await OpenAsync(AboutPageViewModel.PayPalUrl);

    private async void OpenSponsors(object? sender, RoutedEventArgs e) => await OpenAsync(AboutPageViewModel.SponsorsUrl);

    private async void OpenLicence(object? sender, RoutedEventArgs e) => await OpenFileAsync(AboutPageViewModel.LicenceFile);

    private async void OpenNotices(object? sender, RoutedEventArgs e) => await OpenFileAsync(AboutPageViewModel.NoticesFile);

    private async Task OpenFileAsync(string path)
    {
        if (File.Exists(path) && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            await launcher.LaunchUriAsync(new Uri(path)); // a file URI: opened with the app Windows has for it
    }

    private async Task OpenAsync(string url)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            await launcher.LaunchUriAsync(new Uri(url));
    }
}
