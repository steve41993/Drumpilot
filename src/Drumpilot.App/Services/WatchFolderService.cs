using Drumpilot.Data;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.Services;

/// <summary>What "Add all ready" did: added, left for their review, could not be read.</summary>
public sealed record AddAllResult(int Added, int NeedReview, int Failed);

/// <summary>
/// Watch folders (#121): the files directly in the chosen folders that can be imported. New files, and files that changed since they
/// were imported, wait in the library's "To review" list; a file whose content is in the library is linked to its item. Folders are
/// scanned at start and watched while the app runs (no background service); a file removed from a folder leaves the list, its
/// library item stays. Files are only hashed when their size or write time changed.
/// </summary>
public sealed class WatchFolderService : IDisposable
{
    /// <summary>Changes are collected this long before a scan (a download writes a file in many steps).</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);

    private readonly LibraryService _library;
    private readonly ImportService _import;
    private readonly SettingsStore _store;
    private readonly WatchRepository _repository;
    private readonly SynchronizationContext? _context;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _timer;
    private int _busy;
    private volatile bool _disposed;

    public WatchFolderService(LibraryService library, ImportService import, SettingsStore store)
    {
        _library = library;
        _import = import;
        _store = store;
        _repository = new WatchRepository(library.DatabasePath);
        _context = SynchronizationContext.Current;
        _timer = new Timer(_ => _ = ScanAsync());
        // A file imported by any route (review, Ctrl+O, update) is linked at once.
        library.Changed += (_, _) => _ = RelinkAsync();
    }

    /// <summary>Raised after the list changed, on the thread that created the service (the UI thread in the app).</summary>
    public event EventHandler? Changed;

    /// <summary>All watched files (also the imported and dismissed ones).</summary>
    public IReadOnlyList<WatchEntry> Entries { get; private set; } = [];

    /// <summary>The files the library lists to review: new, changed, or not readable; not those of a folder that is not there now.</summary>
    public IReadOnlyList<WatchEntry> Pending => Entries
        .Where(e => e.State is WatchState.ToReview or WatchState.Error && !_unreachable.Contains(Key(Path.GetDirectoryName(e.Path) ?? ""))).ToList();

    private volatile HashSet<string> _unreachable = []; // the folders the last scan could not read (#235)

    /// <summary>A scan or "Add all ready" is running (the dev bridge waits for it).</summary>
    public bool IsBusy => Volatile.Read(ref _busy) > 0;

    public IReadOnlyList<string> Folders =>
        _store.Load().WatchFolders.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Saves the folders, watches them and scans.</summary>
    public Task SetFoldersAsync(IEnumerable<string> folders)
    {
        var list = folders.Select(f => f.Trim()).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _store.Save(_store.Load() with { WatchFolders = string.Join('\n', list) });
        Watch();
        return ScanAsync();
    }

    /// <summary>Starts watching the saved folders and scans them once (app start).</summary>
    public Task StartAsync()
    {
        Watch();
        return ScanAsync();
    }

    public WatchEntry? Find(string path) => Entries.FirstOrDefault(e => string.Equals(e.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    /// <summary>Compares the folders with the stored list: new and changed files are hashed and recognised, removed ones dropped.</summary>
    public Task ScanAsync() => Exclusive(async () =>
    {
        var known = _repository.List().ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var again = false;
        foreach (var folder in Folders)
        {
            List<string> files;
            try
            {
                files = [.. Directory.EnumerateFiles(folder).Where(FileImport.CanWatch).Select(Path.GetFullPath)];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // #235: not there now (a network drive, a USB stick) or not readable: the other folders are scanned all the same, and
                // its files stay in the list, so the dismissed ones do not come back with it.
                unreachable.Add(Key(folder));
                continue;
            }
            foreach (var path in files)
            {
                seen.Add(path);
                var info = new FileInfo(path);
                known.TryGetValue(path, out var entry);
                long size = 0, written = 0;
                string hash;
                try
                {
                    (size, written) = (info.Length, info.LastWriteTimeUtc.Ticks);
                    if (entry is not null && entry.Size == size && entry.LastWrite == written)
                        continue;
                    hash = FileImport.Hash(await File.ReadAllBytesAsync(path));
                }
                catch (IOException)
                {
                    again = true; // still being written: looked at again in a while (#235: no change event may follow)
                    continue;
                }
                catch (UnauthorizedAccessException e)
                {
                    _repository.Save(new WatchEntry(path, size, written, entry?.Hash ?? "", WatchState.Error, entry?.LibraryItemId, default, e.Message));
                    continue;
                }
                if (entry is not null && entry.Hash == hash)
                {
                    _repository.Save(entry with { Size = size, LastWrite = written });
                    continue;
                }
                var item = await _library.FindImportAsync(hash);
                _repository.Save(new WatchEntry(path, size, written, hash, item is null ? WatchState.ToReview : WatchState.Imported,
                    item ?? entry?.LibraryItemId, default, null));
            }
        }
        var gone = known.Keys.Where(p => !seen.Contains(p) && !unreachable.Contains(Key(Path.GetDirectoryName(p) ?? ""))).ToList();
        if (gone.Count > 0)
            _repository.Remove(gone);
        _unreachable = unreachable;
        if (again)
            ScanLater(Retry);
    });

    /// <summary>A file that could not be read yet is looked at again after this (#235).</summary>
    public static readonly TimeSpan Retry = TimeSpan.FromSeconds(10);

    private static string Key(string folder)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException)
        {
            return folder;
        }
    }

    private void ScanLater(TimeSpan delay)
    {
        try
        {
            if (!_disposed)
                _timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Hides a file until it changes again.</summary>
    public Task DismissAsync(string path) => Exclusive(() =>
    {
        if (Find(path) is { } entry)
            _repository.Save(entry with { State = WatchState.Dismissed });
        return Task.CompletedTask;
    });

    /// <summary>
    /// Adds every new file the review would not ask anything about (drum track detected, every sound decided by a default or a
    /// remembered choice, #122) with the file's metadata as a song. Changed files and files that need a decision stay in the list.
    /// </summary>
    public async Task<AddAllResult> AddAllReadyAsync()
    {
        int added = 0, review = 0, failed = 0;
        await Exclusive(async () =>
        {
            foreach (var entry in Entries.Where(e => e.State == WatchState.ToReview).ToList())
            {
                if (entry.IsChanged)
                {
                    review++;
                    continue;
                }
                var result = await _import.AddIfReadyAsync(entry.Path);
                if (result.Error is { } error)
                {
                    failed++;
                    await Task.Run(() => _repository.Save(entry with { State = WatchState.Error, Error = error }));
                }
                else if (result.Item is { } item)
                {
                    added++;
                    await Task.Run(() => _repository.Save(entry with { State = WatchState.Imported, LibraryItemId = item }));
                }
                else
                {
                    review++;
                }
            }
        }, onPool: false);
        return new AddAllResult(added, review, failed);
    }

    // Files waiting for review whose content is now in the library (added or updated by any route) are linked to their item.
    private Task RelinkAsync() => Exclusive(async () =>
    {
        foreach (var entry in _repository.List().Where(e => e.State is WatchState.ToReview or WatchState.Dismissed or WatchState.Error && e.Hash.Length > 0))
        {
            if (await _library.FindImportAsync(entry.Hash) is { } item)
                _repository.Save(entry with { State = WatchState.Imported, LibraryItemId = item, Error = null });
        }
    });

    // One change at a time; the list is reloaded and Changed raised on the creating thread afterwards. Scans run on the thread pool;
    // adding to the library must start on the caller's (UI) thread, because the library raises its Changed event there.
    private async Task Exclusive(Func<Task> work, bool onPool = true)
    {
        Interlocked.Increment(ref _busy);
        try
        {
            await _library.Ready;
            await _gate.WaitAsync();
            try
            {
                await (onPool ? Task.Run(work) : work());
                Entries = await Task.Run(_repository.List);
            }
            finally
            {
                _gate.Release();
            }
            if (_context is null)
                Changed?.Invoke(this, EventArgs.Empty);
            else
                _context.Post(_ => Changed?.Invoke(this, EventArgs.Empty), null);
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
        }
    }

    private void Watch()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        foreach (var folder in Folders.Where(Directory.Exists))
        {
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                };
                FileSystemEventHandler changed = (_, _) => ScanLater(Debounce);
                watcher.Created += changed;
                watcher.Changed += changed;
                watcher.Deleted += changed;
                watcher.Renamed += (_, _) => ScanLater(Debounce);
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                watcher?.Dispose(); // #235: a folder that cannot be watched (some network drives) is still scanned at every start
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _timer.Dispose();
        _gate.Dispose();
    }
}
