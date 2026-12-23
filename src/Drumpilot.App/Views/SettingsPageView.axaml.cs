using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Drumpilot.App.Resources;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Views;

public partial class SettingsPageView : UserControl
{
    /// <summary>Below this width the MIDI tab puts the input card above the mapping (#173).</summary>
    private const double MidiSideBySideFrom = 1000;

    public SettingsPageView()
    {
        InitializeComponent();
        MidiTab.SizeChanged += (_, e) => MidiTab.Classes.Set("narrow", e.NewSize.Width < MidiSideBySideFrom);
        DataContextChanged += (_, _) =>
        {
            if (Mapping is { } mapping)
                mapping.PropertyChanged += (_, e) =>
                {
                    // The learn wizard takes the keyboard: Enter / Space press Skip (or Done for the pedal), Esc stops (#26).
                    if (e.PropertyName is nameof(MappingViewModel.IsLearning) or nameof(MappingViewModel.IsPedalStep) && mapping.IsLearning)
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => (mapping.IsPedalStep ? FinishPedalButton : SkipLearnButton).Focus());
                };
            if ((DataContext as SettingsPageViewModel)?.Latency is { } latency)
                latency.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(LatencyViewModel.IsRunning) && latency.IsRunning)
                        RequestFrame(latency);
                };
        };
    }

    // While the latency test runs, the circle of the click that sounds now follows the audio clock at display rate.
    private void RequestFrame(LatencyViewModel latency) => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ =>
    {
        latency.Update();
        if (latency.IsRunning)
            RequestFrame(latency);
    });

    private PlaybackSettingsViewModel? Playback => (DataContext as SettingsPageViewModel)?.Playback;

    private async void ChooseCustomSound(object? sender, RoutedEventArgs e)
    {
        if (await PickWavAsync() is { } path && Playback is { } playback)
            playback.CustomSoundPath = path;
    }

    private async void ChooseCustomAccent(object? sender, RoutedEventArgs e)
    {
        if (await PickWavAsync() is { } path && Playback is { } playback)
            playback.CustomAccentPath = path;
    }

    private async void ChooseSoundFont(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync(Strings.SoundFontFilter, "*.sf2", "*.sf3") is { } path && Playback is { } playback)
            playback.SoundFontPath = path;
    }

    // #86: the user's own sample kit (stays on their PC under its own licence).
    private async void ChooseKit(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync(Strings.KitFilter, "*.sfz") is { } path && Playback is { } playback)
            playback.KitPath = path;
    }

    // #200: a sample kit as the kit's own sounds.
    private async void ChooseKitSounds(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync(Strings.KitFilter, "*.sfz") is { } path && Playback is { } playback)
            playback.UseKitSounds(path);
    }

    // #157: the user's own HTDemucs file for drum removal (ADR-0008: never shipped or downloaded by the app).
    private async void ChooseDrumRemovalModel(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync(Strings.DrumRemovalFilter, "*.onnx") is { } path && Playback is { } playback)
            playback.DrumRemovalModelPath = path;
    }

    private async void OpenDrumRemovalLink(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            await launcher.LaunchUriAsync(new Uri("https://" + Strings.DrumRemovalLink));
    }

    private MappingViewModel? Mapping => (DataContext as SettingsPageViewModel)?.Mapping;

    private async void ExportMapping(object? sender, RoutedEventArgs e)
    {
        if (Mapping is not { } mapping || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = mapping.ExportFileName,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType(Strings.MappingFileFilter) { Patterns = ["*.json"] }],
        });
        if (file is null)
            return;
        try
        {
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(mapping.ExportJson());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            mapping.ShowFileError(error);
        }
    }

    private async void ImportMapping(object? sender, RoutedEventArgs e)
    {
        if (await PickAsync(Strings.MappingFileFilter, "*.json") is not { } path || Mapping is not { } mapping)
            return;
        try
        {
            await mapping.ImportJsonAsync(await File.ReadAllTextAsync(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            mapping.ShowFileError(error);
        }
    }

    private void FocusRename(object? sender, RoutedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => RenameBox.Focus());

    // Enter commits a table cell like leaving it does.
    private void CommitOnEnter(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter && sender is TextBox box)
        {
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }
    }

    // Enter in a row's add box adds the typed note as a chip (#118).
    private void AddNoteOnEnter(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter && sender is TextBox { DataContext: PadRowViewModel row })
        {
            row.AddNoteCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void AddWatchFolder(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as SettingsPageViewModel)?.WatchFolders is not { } watch || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = Strings.WatchAddFolder });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            await watch.AddAsync(path);
    }

    // #195: the snippet for the assistant's MCP configuration.
    private async void CopyAssistantSnippetClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, SettingsPageViewModel.AssistantSnippet);
        AssistantCopied.IsVisible = true;
    }

    // #88: the backup is one zip file.
    private async void BackupNow(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as SettingsPageViewModel)?.Backup is not { } backup || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.BackupNow,
            SuggestedFileName = backup.SuggestedFileName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType(Strings.BackupFilter) { Patterns = ["*.zip"] }],
        });
        if (file?.TryGetLocalPath() is { } path)
            await backup.BackupAsync(path);
    }

    private async void RestoreBackup(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as SettingsPageViewModel)?.Backup is not { } backup)
            return;
        if (await PickAsync(Strings.BackupFilter, "*.zip") is { } path)
            await backup.RestoreAsync(path);
    }

    private Task<string?> PickWavAsync() => PickAsync(Strings.MetronomeWavFilter, "*.wav");

    private async Task<string?> PickAsync(string filterName, params string[] patterns)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = patterns }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
