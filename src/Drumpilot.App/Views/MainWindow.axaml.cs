using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

public partial class MainWindow : Window
{
    private readonly SettingsStore? _store;
    private readonly MainWindowViewModel? _viewModel;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;
    private PixelPoint _normalPosition;
    private Size _normalSize;

    /// <summary>Below this client width the window gets the compact layout (#173): the sidebar shows only its icons.</summary>
    public const double CompactBelow = 1200;

    // Used by the XAML designer.
    public MainWindow() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty)
            Classes.Set("compact", ClientSize.Width < CompactBelow);
    }

    public MainWindow(SettingsStore store, MainWindowViewModel viewModel) : this()
    {
        _store = store;
        _viewModel = viewModel;
        viewModel.PickImportFile = PickImportFileAsync;
        DataContext = viewModel;
        viewModel.Commands.Register("window.fullScreen", Strings.CommandFullScreen, "F11", CommandScope.Global, ToggleFullScreen);

        RestorePlacement(store.Load().MainWindow);
        PositionChanged += (_, _) => RememberNormalBounds();
        Resized += (_, _) => RememberNormalBounds();
        Closing += OnClosing;
        // Tunnel so shortcuts work regardless of which control has focus; their key-up is swallowed too (#115).
        ShortcutKeys.Attach(this, e =>
        {
            OnPreviewKeyDown(this, e);
            return e.Handled;
        });
        AddHandler(TextInputEvent, OnPreviewTextInput, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.IsPlayPoppedOut))
                UpdatePlayWindow();
        };
    }

    private PlayWindow? _playWindow;

    // The play view in its own window opens and closes with the view model's flag (#22).
    private void UpdatePlayWindow()
    {
        if (_viewModel is null || _store is null)
            return;
        if (_viewModel.IsPlayPoppedOut && _playWindow is null)
        {
            _playWindow = new PlayWindow(_store, _viewModel);
            _playWindow.Closed += (_, _) => _playWindow = null;
            _playWindow.Show();
        }
        else if (!_viewModel.IsPlayPoppedOut && _playWindow is { } window)
        {
            _playWindow = null;
            window.Close();
        }
    }

    // The file dialog for Import… (#38): Guitar Pro, MusicXML, MIDI and PDF (#73).
    private async Task<string?> PickImportFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(Drumpilot.App.Resources.Strings.ImportFileFilter) { Patterns = [.. Services.ImportService.Patterns] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private bool TextInputFocused => FocusManager?.GetFocusedElement() is TextBox;

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null)
            return;
        if (_viewModel.Dialog.IsOpen)
        {
            // A question is open: only its answers, nothing behind it.
            if (e.Key is Key.Enter or Key.Return)
                _viewModel.Dialog.Choose(DialogChoice.Primary);
            else if (e.Key == Key.Escape)
                _viewModel.Dialog.Choose(DialogChoice.Cancel);
            e.Handled = e.Key != Key.Tab;
            return;
        }
        if (e.Key == Key.Escape && _viewModel.IsCheatSheetOpen)
        {
            _viewModel.IsCheatSheetOpen = false;
            e.Handled = true;
            return;
        }
        // A shortcut such as Ctrl+S must see what was just typed: commit the focused text box first (its bindings update on focus loss).
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && FocusManager?.GetFocusedElement() is TextBox box)
            BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
        e.Handled = _viewModel.Commands.TryExecute(e.Key, e.KeyModifiers, _viewModel.ActiveScope, TextInputFocused);
    }

    // "?" depends on the keyboard layout (Shift+ß on German keyboards), so it is matched as typed text.
    private void OnPreviewTextInput(object? sender, TextInputEventArgs e)
    {
        if (_viewModel is not null && e.Text == "?" && !TextInputFocused)
        {
            _viewModel.ToggleCheatSheet();
            e.Handled = true;
        }
    }

    private bool _closeConfirmed;

    // Unsaved editor changes are asked about before the window closes (save / discard / cancel), like when opening another item.
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_viewModel is null || _closeConfirmed || !_viewModel.Editor.IsDirty)
        {
            SavePlacement();
            return;
        }
        e.Cancel = true;
        if (await _viewModel.Editor.ConfirmLeaveAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _stateBeforeFullScreen;
        }
        else
        {
            _stateBeforeFullScreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    private void RestorePlacement(WindowPlacement? placement)
    {
        if (placement is null)
            return;
        var position = new PixelPoint(placement.X, placement.Y);
        // Only restore if that spot is still on a connected monitor.
        if (Screens.All.Any(s => s.WorkingArea.Contains(position)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = position;
        }
        Width = Math.Max(MinWidth, placement.Width);
        Height = Math.Max(MinHeight, placement.Height);
        _normalPosition = position;
        _normalSize = new Size(Width, Height);
        if (placement.Maximized)
            WindowState = WindowState.Maximized;
    }

    private void RememberNormalBounds()
    {
        if (WindowState != WindowState.Normal)
            return;
        _normalPosition = Position;
        _normalSize = ClientSize;
    }

    private void SavePlacement()
    {
        if (_store is null)
            return;
        RememberNormalBounds();
        var maximized = WindowState == WindowState.Maximized
            || (WindowState == WindowState.FullScreen && _stateBeforeFullScreen == WindowState.Maximized);
        var placement = new WindowPlacement(_normalPosition.X, _normalPosition.Y, _normalSize.Width, _normalSize.Height, maximized);
        _store.Save(_store.Load() with { MainWindow = placement });
    }
}
