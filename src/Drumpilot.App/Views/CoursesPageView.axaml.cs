using Avalonia.Controls;

namespace Drumpilot.App.Views;

public partial class CoursesPageView : UserControl
{
    private ViewModels.CoursesPageViewModel? _viewModel;

    public CoursesPageView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
                _viewModel.FocusRequested -= OnFocusRequested;
            _viewModel = DataContext as ViewModels.CoursesPageViewModel;
            if (_viewModel is not null)
                _viewModel.FocusRequested += OnFocusRequested;
        };
    }

    private async void ImportBook(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(Drumpilot.App.Resources.Strings.BooksFilter) { Patterns = ["*" + Drumpilot.Data.BookFile.Extension, "*" + Drumpilot.Data.BookFile.OldExtension] }],
        });
        if (files.Count > 0 && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(files[0]) is { } path)
            await _viewModel.ImportBookAsync(path);
    }

    // A new course: its name is ready to type over.
    private void OnFocusRequested(object? sender, string target) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        });
}
