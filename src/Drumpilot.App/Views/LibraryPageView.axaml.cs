using Avalonia.Platform.Storage;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Drumpilot.App.Views;

public partial class LibraryPageView : UserControl
{
    private ViewModels.LibraryPageViewModel? _viewModel;

    /// <summary>Table widths below which the source and last-practised columns, and then the type, are left out (#173).</summary>
    private const double NarrowBelow = 760, NarrowerBelow = 580;

    public LibraryPageView()
    {
        InitializeComponent();
        // A double click opens the item in the editor, like Enter.
        Rows.DoubleTapped += (_, _) => (DataContext as ViewModels.LibraryPageViewModel)?.EditCommand.Execute(null);
        // #173: a narrow table drops its less needed columns, so the title keeps room.
        Table.SizeChanged += (_, e) =>
        {
            Table.Classes.Set("narrow", e.NewSize.Width < NarrowBelow);
            Table.Classes.Set("narrower", e.NewSize.Width < NarrowerBelow);
        };
        // #161: Enter adds the typed (or highlighted) tag, a click on a suggestion adds it, Backspace in the empty box removes the last chip.
        TagBox.AddHandler(KeyDownEvent, OnTagKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Not on a selection change: the box selects a suggestion by itself when the typed text matches one ("Rock" in "Rocksteady").
        // The press: the box takes the suggestion and closes its list on it, so the release never reaches the list.
        TagBox.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is ViewModels.TagSuggestion pick)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AddTag(pick.Name));
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
                _viewModel.FocusRequested -= OnFocusRequested;
            _viewModel = DataContext as ViewModels.LibraryPageViewModel;
            if (_viewModel is not null)
            {
                _viewModel.FocusRequested += OnFocusRequested;
                // #161: saving a tag reloads the list, which hides the detail for a moment and takes the focus; the next tag is typed
                // right away, so the box gets it back.
                var vm = _viewModel;
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(vm.Selected) && vm.Selected is not null && _refocusTag && vm == _viewModel)
                    {
                        _refocusTag = false;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => TagBox.Focus());
                    }
                };
            }
        };
    }

    private void OnTagKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (_viewModel is null)
            return;
        if (e.Key == Avalonia.Input.Key.Enter)
        {
            AddTag(TagBox.IsDropDownOpen && TagBox.SelectedItem is ViewModels.TagSuggestion pick ? pick.Name : TagBox.Text);
            e.Handled = true;
        }
        else if (e.Key == Avalonia.Input.Key.Back && string.IsNullOrEmpty(TagBox.Text))
        {
            _refocusTag = _viewModel.ItemTags.Count > 0;
            _viewModel.RemoveLastTag();
            e.Handled = true;
        }
    }

    private bool _refocusTag;

    private void AddTag(string? name)
    {
        _refocusTag = _viewModel?.AddTag(name) == true;
        TagBox.IsDropDownOpen = false;
        TagBox.SelectedItem = null;
        TagBox.Text = "";
    }

    // #63: an audio file as the selected item's backing track.
    private async void AttachBacking(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(Drumpilot.App.Resources.Strings.BackingFilter)
                { Patterns = ["*.mp3", "*.wav", "*.flac", "*.m4a", "*.aac", "*.ogg", "*.wma"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.AttachBackingAsync(path);
    }

    // #169: a drumless version of the recording made elsewhere; the alignment page opens with it.
    private async void UseOwnDrumless(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(Drumpilot.App.Resources.Strings.BackingFilter)
                { Patterns = ["*.mp3", "*.wav", "*.flac", "*.m4a", "*.aac", "*.ogg", "*.wma"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            await vm.UseOwnDrumlessAsync(path);
    }

    // #80, #177: the selected song as a Guitar Pro, MIDI or MusicXML file, where the player chooses.
    private void ExportGuitarPro(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        _ = ExportAsync(Drumpilot.Notation.Export.ExportFormat.GuitarPro, Drumpilot.App.Resources.Strings.LibraryExportGuitarProFilter);

    private void ExportMusicXml(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        _ = ExportAsync(Drumpilot.Notation.Export.ExportFormat.MusicXml, Drumpilot.App.Resources.Strings.LibraryExportMusicXmlFilter);

    private void ExportMidi(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        _ = ExportAsync(Drumpilot.Notation.Export.ExportFormat.Midi, Drumpilot.App.Resources.Strings.LibraryExportMidiFilter);

    // #178: the notation as a PDF, or opened in the PDF viewer to print it.
    private async void ExportPdf(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is not { PdfFileName: { } name } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            SuggestedFileName = name,
            DefaultExtension = "pdf",
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(Drumpilot.App.Resources.Strings.LibraryExportPdfFilter) { Patterns = ["*.pdf"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
            await vm.ExportPdfAsync(path);
    }

    private async void Print(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is not { } vm || TopLevel.GetTopLevel(this)?.Launcher is not { } launcher)
            return;
        if (await vm.PreparePrintAsync() is { } path)
            await launcher.LaunchFileInfoAsync(new FileInfo(path));
    }

    private async Task ExportAsync(Drumpilot.Notation.Export.ExportFormat format, string filter)
    {
        if (_viewModel is not { } vm || vm.ExportFileName(format) is not { } name || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var extension = Drumpilot.Notation.Export.SongExport.Extension(format);
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            SuggestedFileName = name,
            DefaultExtension = extension.TrimStart('.'),
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(filter) { Patterns = ["*" + extension] }],
        });
        if (file?.TryGetLocalPath() is { } path)
            await vm.ExportFileAsync(format, path);
    }

    // F2 renames the selected item, Ctrl+F searches (#39).
    private void OnFocusRequested(object? sender, string target)
    {
        var box = target == "title" ? TitleBox : SearchBox;
        // After the key press is handled; focusing inside the handler would be undone.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
    }
}
