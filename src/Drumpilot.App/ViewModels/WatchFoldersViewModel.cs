using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>Settings → Library: the watch folders (#121). Their new files wait in the library's "To review" list.</summary>
public sealed partial class WatchFoldersViewModel : ObservableObject
{
    private static readonly CompositeFormat StatusFormat = CompositeFormat.Parse(Strings.WatchStatus);

    private readonly WatchFolderService _watch;

    public WatchFoldersViewModel(WatchFolderService watch)
    {
        _watch = watch;
        watch.Changed += (_, _) => Refresh();
        Refresh();
    }

    public ObservableCollection<string> Folders { get; } = [];

    public bool HasFolders => Folders.Count > 0;

    [ObservableProperty]
    private string _status = "";

    public Task AddAsync(string folder) => _watch.SetFoldersAsync([.. Folders, folder]);

    [RelayCommand]
    private Task RemoveAsync(string folder) => _watch.SetFoldersAsync(Folders.Where(f => f != folder).ToList());

    [RelayCommand]
    private Task ScanAsync() => _watch.ScanAsync();

    private void Refresh()
    {
        Folders.Clear();
        foreach (var folder in _watch.Folders)
            Folders.Add(folder);
        OnPropertyChanged(nameof(HasFolders));
        var files = _watch.Entries.Count;
        Status = Folders.Count == 0 ? Strings.WatchNoFolders
            : string.Format(CultureInfo.CurrentCulture, StatusFormat, files, _watch.Entries.Count(e => e.State is WatchState.ToReview or WatchState.Error));
    }
}
