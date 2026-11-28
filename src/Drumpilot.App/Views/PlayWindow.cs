using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

/// <summary>
/// The play view in its own window, e.g. on a TV next to the kit while the main window stays on the desktop (#22, from #10).
/// Its monitor and size are remembered like the main window's; the Play shortcuts work in it.
/// </summary>
public sealed class PlayWindow : Window
{
    private readonly SettingsStore _store;
    private readonly MainWindowViewModel _viewModel;

    public PlayWindow(SettingsStore store, MainWindowViewModel viewModel)
    {
        _store = store;
        _viewModel = viewModel;
        Title = $"{Strings.AppTitle} – {Strings.PlayTitle}";
        Width = 1280;
        Height = 800;
        MinWidth = 900;
        MinHeight = 560;
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BackgroundBrush");
        Content = new PlayPageView { DataContext = viewModel.Play };
        if (store.Load().PlayWindow is { } placement && Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(placement.X, placement.Y))))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(placement.X, placement.Y);
            Width = placement.Width;
            Height = placement.Height;
            if (placement.Maximized)
                WindowState = WindowState.Maximized;
        }
        ShortcutKeys.Attach(this, e => _viewModel.Commands.TryExecute(e.Key, e.KeyModifiers, CommandScope.Play, FocusManager?.GetFocusedElement() is TextBox));
        Closing += (_, _) =>
        {
            var maximized = WindowState == WindowState.Maximized;
            _store.Save(_store.Load() with { PlayWindow = new WindowPlacement(Position.X, Position.Y, Bounds.Width, Bounds.Height, maximized) });
            if (_viewModel.IsPlayPoppedOut)
                _viewModel.ClosePlay();
        };
    }
}
