using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.Audio.Stems;

namespace Drumpilot.App.Services;

/// <summary>
/// Removes the drums from a song's backing track (#157, ADR-0008), one song at a time, in the background: it keeps going when the
/// library is left. The model comes from Settings → Audio: an HTDemucs file the user downloaded, else the bundled Spleeter.
/// </summary>
public sealed partial class DrumRemovalService(LibraryService library, SettingsStore store, Func<DrumRemovalSettings, IDrumSeparator>? create = null)
    : ObservableObject
{
    private Action? _cancel; // cancels the running removal (its token source is disposed with the run)

    /// <summary>The item whose drums are being removed; null while nothing runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private int? _itemId;

    public bool IsRunning => ItemId is not null;

    /// <summary>0–1.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>Why the last run failed (no model, a file that is no HTDemucs, a recording that cannot be decoded); empty otherwise.</summary>
    [ObservableProperty]
    private string _error = "";

    /// <summary>The item the <see cref="Error"/> belongs to.</summary>
    public int? ErrorItemId { get; private set; }

    /// <summary>A run ended (done, cancelled or failed) for this item.</summary>
    public event Action<int>? Finished;

    /// <summary>The settings' model: the HTDemucs file, else the bundled Spleeter.</summary>
    public DrumRemovalSettings Settings => store.Load().DrumRemoval;

    public static IDrumSeparator Create(DrumRemovalSettings settings) => settings.ModelPath is { } path
        ? new DemucsSeparator(path, settings.HighQuality)
        : new SpleeterSeparator(DrumModels.BundledSpleeterDirectory);

    /// <summary>Removes the drums of item <paramref name="id"/>'s backing track; false if another song is busy, it was cancelled or it failed.</summary>
    public async Task<bool> RemoveDrumsAsync(int id)
    {
        if (IsRunning)
            return false;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel.Cancel;
        (ErrorItemId, Progress, Error, ItemId) = (null, 0, "", id);
        try
        {
            var settings = Settings;
            using var separator = await Task.Run(() => (create ?? Create)(settings), cancel.Token); // HTDemucs takes a while to load
            var progress = new Progress<double>(p =>
            {
                if (ItemId == id)
                    Progress = p;
            });
            return await library.RemoveDrumsAsync(id, separator, progress, cancel.Token) is not null;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException
                                      or PlatformNotSupportedException)
        {
            ErrorItemId = id; // before the message: its change makes the library read both
            Error = e.Message;
            return false;
        }
        finally
        {
            _cancel = null;
            ItemId = null;
            Finished?.Invoke(id);
        }
    }

    /// <summary>Stops the running removal; nothing is stored.</summary>
    public void Cancel() => _cancel?.Invoke();
}
