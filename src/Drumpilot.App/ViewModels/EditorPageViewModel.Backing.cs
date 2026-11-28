using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>A choice of the editor's backing switch (#158).</summary>
public sealed record BackingPartOption(BackingPart Part, string Label);

/// <summary>
/// #158: the edited library song's recording plays with the editor, aligned as in the play view (its drumless intro in front, the
/// tempo following the recording). A switch picks Full, No drums or Drums only (Ctrl+B), to transcribe by ear; the last two need
/// the drumless version (#68), which the editor can make too.
/// </summary>
public sealed partial class EditorPageViewModel
{
    private static readonly CompositeFormat EditorDrumsRemovingFormat = CompositeFormat.Parse(Strings.DrumsRemoving);

    private BackingInfo? _backing;
    private string? _drumlessPath;
    private int _introBars; // written bars of the drumless intro in front of the song while the recording plays (#142)
    private Song? _playedFrom; // the editor's song the playing song was made from
    private DrumRemovalService? _drumRemoval;

    /// <summary>The song has a recording (attached in the library).</summary>
    public bool HasBacking => _backing is not null;

    /// <summary>The recording's file name.</summary>
    public string BackingName => _backing?.Name ?? "";

    /// <summary>The recording's drumless version exists: No drums and Drums only can play.</summary>
    public bool HasDrumless => _drumlessPath is not null;

    public IReadOnlyList<BackingPartOption> BackingParts { get; } =
    [
        new(BackingPart.Full, Strings.EditorBackingFull),
        new(BackingPart.NoDrums, Strings.EditorBackingNoDrums),
        new(BackingPart.DrumsOnly, Strings.EditorBackingDrumsOnly),
    ];

    /// <summary>Which part of the recording plays in the editor (Full until its drums are removed).</summary>
    [ObservableProperty]
    private BackingPartOption? _selectedBackingPart;

    public BackingPart BackingPart => HasDrumless ? SelectedBackingPart?.Part ?? BackingPart.Full : BackingPart.Full;

    partial void OnSelectedBackingPartChanged(BackingPartOption? value)
    {
        if (value is not null && value.Part != BackingPart.Full && !HasDrumless)
        {
            SelectedBackingPart = BackingParts[0]; // only Full until the drums are removed
            return;
        }
        if (IsActiveBacking && Audio is not null)
            Audio.BackingPart = BackingPart;
    }

    // The main window says whether the editor is the page in use (#159): only then its switch applies.
    internal bool IsActiveBacking { get; set; }

    /// <summary>Ctrl+B: Full → No drums → Drums only → Full (only Full until the drums are removed).</summary>
    public void CycleBackingPart()
    {
        if (!HasDrumless)
            return;
        var index = BackingParts.ToList().IndexOf(SelectedBackingPart ?? BackingParts[0]);
        SelectedBackingPart = BackingParts[(index + 1) % BackingParts.Count];
    }

    public string BackingSwitchTip { get; private set; } = "";

    /// <summary>Drum removal for the recording (#157); set by the main window.</summary>
    public DrumRemovalService? DrumRemoval
    {
        get => _drumRemoval;
        set
        {
            _drumRemoval = value;
            if (value is null)
                return;
            value.PropertyChanged += (_, _) => ShowDrumRemoval();
            value.Finished += id =>
            {
                ShowDrumRemoval();
                if (id == LibraryItemId)
                    _ = LoadBackingAsync();
            };
        }
    }

    public bool IsRemovingDrums => _drumRemoval?.ItemId is { } id && id == LibraryItemId;

    public string DrumsRemovingText => IsRemovingDrums
        ? string.Format(CultureInfo.CurrentCulture, EditorDrumsRemovingFormat, Math.Round(100 * _drumRemoval!.Progress))
        : "";

    private bool CanRemoveDrums() => HasBacking && !HasDrumless && _drumRemoval is { IsRunning: false };

    [RelayCommand(CanExecute = nameof(CanRemoveDrums))]
    private async Task RemoveDrums()
    {
        if (LibraryItemId is { } id && _drumRemoval is { } removal)
            await removal.RemoveDrumsAsync(id);
    }

    private void ShowDrumRemoval()
    {
        OnPropertyChanged(nameof(IsRemovingDrums));
        OnPropertyChanged(nameof(DrumsRemovingText));
        RemoveDrumsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Loads the recording of the edited library song (none for a song that is not stored) into the audio service, where the editor
    /// plays it; called by the main window when the editor becomes the page in use, and after a drum removal.
    /// </summary>
    public async Task LoadBackingAsync()
    {
        var entry = LibraryItemId is { } id ? await _library.FindAsync(id) : null;
        _backing = entry?.Backing;
        _drumlessPath = _backing is { } backing ? _library.DrumlessOf(backing)?.Path : null;
        if (SelectedBackingPart is null || (!HasDrumless && SelectedBackingPart.Part != BackingPart.Full))
            SelectedBackingPart = BackingParts[0];
        OnPropertyChanged(nameof(HasBacking));
        OnPropertyChanged(nameof(BackingName));
        OnPropertyChanged(nameof(HasDrumless));
        OnPropertyChanged(nameof(BackingPart));
        ShowDrumRemoval();
        if (Audio is null || !IsActiveBacking)
            return;
        Audio.BackingPart = BackingPart;
        var (played, offsetMs) = Played(Song);
        await Audio.SetBackingAsync(_backing is { } b ? _library.MediaPath(b.File) : null, played, offsetMs, _drumlessPath);
    }

    // The song as it plays with its recording (#64, #142, #146): the drumless intro in front and the tempo of the recording, and
    // where the song starts in the recording. Without a recording, the song itself.
    private (Song Song, double OffsetMs) Played(Song song)
    {
        _introBars = 0;
        if (_backing is not { } backing)
            return (song, 0);
        if (backing is { Intro: not null, Anchors.Count: 0, OffsetMs: < 0 })
            backing = backing with { OffsetMs = 0 };
        if (backing.Intro is { } intro)
        {
            song = SongIntro.Prepend(song, intro);
            _introBars = intro.Measures.Count;
        }
        var alignment = BackingAlignment.Of(new Timeline(song), backing.Anchors, backing.OffsetMs, backing.Speed);
        return (alignment.Tempo is { } tempo ? song with { PlayedTempo = tempo } : song, alignment.OffsetMs);
    }

    // The song to play now: with a recording the played song, which the recording follows (it plays only with that very song).
    private Song SongToPlay(Song song)
    {
        _playedFrom = song;
        if (_backing is null || Audio is null)
            return song;
        var (played, offsetMs) = Played(song);
        Audio.RetargetBacking(played);
        if (Audio.Backing is { } track)
            track.OffsetMs = offsetMs;
        return played;
    }
}
