using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

public enum LibraryFilter
{
    All,
    Songs,
    Techniques,

    /// <summary>Files of the watch folders waiting for their review (#121).</summary>
    ToReview,
}

public sealed record LibrarySortOption(bool ByTitle, string Label);

/// <summary>One row of the library table (mockup 05): practice values from the tempo progress (#53) and the stored runs (#57).</summary>
public sealed class LibraryRow(LibraryEntry entry)
{
    private static readonly CompositeFormat DaysAgoFormat = CompositeFormat.Parse(Strings.LibraryDaysAgo);

    public LibraryEntry Entry { get; } = entry;
    public int Id => Entry.Id;
    public string Title => Entry.Title;
    public string Subtitle => Entry.Artist ?? Strings.LibraryOwnExercise;
    public bool IsTechnique => Entry.Type == LibraryItemType.Technique;
    public string TypeText => IsTechnique ? Strings.TypeTechnique : Strings.TypeSong;

    private TempoProgress Progress => new(Entry.BestCleanBpm, Entry.GoalTempo, IsTechnique);

    /// <summary>"best 76", "✓ reached" or "not started" (#53); the goal stands on the right.</summary>
    public string TempoLeft => Progress.Left;

    /// <summary>The best clean tempo as a share of the goal tempo (#53), 0–1.</summary>
    public double TempoShare => Progress.Share;

    /// <summary>"goal 90" for techniques, "orig. 92" for songs.</summary>
    public string TempoRight => Progress.Right;

    /// <summary>The accuracy of the last stored run (#57) with its difficulty (#149), "92 % (Normal)"; "—" when never played.</summary>
    public string Accuracy => Entry.Practice?.LastAccuracy is { } accuracy ? AccuracyGrades.Text(accuracy, Entry.Practice.LastDifficulty) : "—";

    /// <summary>The last accuracy as a share (0–1) for its bar; 0 when never played.</summary>
    public double AccuracyShare => Entry.Practice?.LastAccuracy ?? 0;

    public bool HasAccuracy => Entry.Practice?.LastAccuracy is not null;

    /// <summary>The grade band of the last accuracy ("A"), which colours its bar (#149).</summary>
    public string AccuracyGrade => AccuracyGrades.Band(Entry.Practice?.LastAccuracy);

    /// <summary>"today", "yesterday", "3 days ago", a date, or "never" (#57).</summary>
    public string LastPractised => Entry.Practice is { } practice ? Ago(practice.LastPractisedAt.LocalDateTime, DateTime.Now) : Strings.LibraryNever;

    internal static string Ago(DateTime at, DateTime now) => (now.Date - at.Date).Days switch
    {
        <= 0 => Strings.LibraryToday,
        1 => Strings.LibraryYesterday,
        < 14 and var days => string.Format(CultureInfo.CurrentCulture, DaysAgoFormat, days),
        _ => at.ToString("d", CultureInfo.CurrentCulture),
    };
    public string Source => Entry.SourceFormat?.ToUpperInvariant() ?? Strings.LibrarySourceEditor;

    /// <summary>The best Perform grade (#40); empty when never performed.</summary>
    public string GradeText => Entry.BestGrade?.ToString() ?? "";

    public bool HasGrade => Entry.BestGrade is not null;
}

/// <summary>A tag filter chip; all switched-on chips must match.</summary>
/// <summary>A file of a watch folder waiting for its review (#121): new, changed since it was imported, or not readable.</summary>
public sealed class WatchRow(WatchEntry entry, string? itemTitle)
{
    private static readonly CompositeFormat ChangedFormat = CompositeFormat.Parse(Strings.WatchChanged);

    public WatchEntry Entry { get; } = entry;
    public string Path => Entry.Path;
    public string FileName => System.IO.Path.GetFileName(Entry.Path);
    public string Folder => System.IO.Path.GetDirectoryName(Entry.Path) ?? "";
    public bool IsChanged => Entry.IsChanged;
    public bool HasError => Entry.State == WatchState.Error;

    public string Status => HasError ? Entry.Error ?? ""
        : IsChanged ? string.Format(CultureInfo.CurrentCulture, ChangedFormat, itemTitle ?? FileName)
        : Strings.WatchNew;

    public string Seen => Entry.FirstSeen.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}

public sealed partial class TagChip(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    private bool _isOn;
}

/// <summary>A tag of the library with the number of items that carry it: a suggestion of the add box (#161).</summary>
public sealed record TagSuggestion(string Name, int Count)
{
    // The add box filters and completes by this text.
    public override string ToString() => Name;
}

/// <summary>
/// The library (#17, mockup 05): songs and techniques with filter, search, tag chips and sorting, plus a detail panel with a
/// notation preview where type and tags are edited (owner decision). Practise, Perform, Import, Export and History come later
/// and are in place but disabled.
/// </summary>
/// <summary>A choice of the export (#55): a section or the whole song, as written bars (1-based).</summary>
public sealed record ExportChoice(string Label, int First, int Last)
{
    public string Text => Label + " · " + First + "–" + Last;
}

/// <summary>An entry of the strictness box of an exercise (#52): null = its practice type's default.</summary>
public sealed record StrictnessChoice(Strictness? Value, string Label);

public sealed partial class LibraryPageViewModel : PageViewModel
{
    private static readonly CompositeFormat AllFormat = CompositeFormat.Parse(Strings.LibraryAll);
    private static readonly CompositeFormat SongsFormat = CompositeFormat.Parse(Strings.LibrarySongs);
    private static readonly CompositeFormat TechniquesFormat = CompositeFormat.Parse(Strings.LibraryTechniques);
    private static readonly CompositeFormat InfoFormat = CompositeFormat.Parse(Strings.LibraryInfo);
    private static readonly CompositeFormat DeleteFormat = CompositeFormat.Parse(Strings.DialogDeleteMessage);
    private static readonly CompositeFormat ToReviewFormat = CompositeFormat.Parse(Strings.LibraryToReview);
    private static readonly CompositeFormat AddAllFormat = CompositeFormat.Parse(Strings.WatchAddAllResult);
    private static readonly CompositeFormat PassRuleFormat = CompositeFormat.Parse(Strings.LibraryPassRuleText);
    private static readonly CompositeFormat OriginFormat = CompositeFormat.Parse(Strings.LibraryOrigin);
    private static readonly CompositeFormat SessionsTipFormat = CompositeFormat.Parse(Strings.LibrarySessionsTip);
    private static readonly CompositeFormat IntroFormat = CompositeFormat.Parse(Strings.BackingIntroBars);

    private readonly LibraryService _library;
    private readonly IDialogs _dialogs;
    private readonly Func<int?, Task<bool>> _openInEditor;
    private readonly Action<Song, string, LibraryItemType>? _practise;
    private IReadOnlyList<LibraryEntry> _all = [];
    private int _detailVersion;

    public LibraryPageViewModel(CommandRegistry commands, LibraryService library, IDialogs dialogs, Func<int?, Task<bool>> openInEditor,
        Action<Song, string, LibraryItemType>? practise = null)
        : base(Strings.NavLibrary, CommandScope.Library)
    {
        _library = library;
        _dialogs = dialogs;
        _openInEditor = openInEditor;
        _practise = practise;
        _selectedSort = SortOptions[0];
        _library.WhenChanged(RefreshAsync);

        NewExerciseTip = commands.Register("library.newExercise", Strings.CommandNewExercise, "Ctrl+N", CommandScope.Library,
            () => NewExerciseCommand.Execute(null)).TitleWithGesture;
        EditTip = commands.Register("library.edit", Strings.CommandEditItem, "Enter", CommandScope.Library,
            () => EditCommand.Execute(null)).TitleWithGesture;
        DeleteTip = commands.Register("library.delete", Strings.CommandDeleteItem, "Delete", CommandScope.Library,
            () => DeleteCommand.Execute(null)).TitleWithGesture;
        PractiseTip = commands.Register("library.practise", Strings.CommandPractise, "P", CommandScope.Library,
            () => PractiseCommand.Execute(null)).TitleWithGesture;
        PerformTip = commands.Register("library.perform", Strings.CommandPerformItem, "Shift+P", CommandScope.Library,
            () => PerformCommand.Execute(null)).TitleWithGesture;
        RenameTip = commands.Register("library.rename", Strings.CommandRenameItem, "F2", CommandScope.Library,
            () => { if (Selected is not null) FocusRequested?.Invoke(this, "title"); }).TitleWithGesture;
        commands.Register("library.search", Strings.CommandSearchLibrary, "Ctrl+F", CommandScope.Library, () => FocusRequested?.Invoke(this, "search"));
    }

    public string NewExerciseTip { get; }
    public string EditTip { get; }
    public string DeleteTip { get; }
    public string RenameTip { get; }

    /// <summary>Import… (#38): set by the main window, which shows the file dialog and the review.</summary>
    public Func<Task>? Import { get; set; }

    public string ImportTip { get; } = Strings.CommandImport + " (Ctrl+O)";

    [RelayCommand]
    private Task ImportAsync() => Import?.Invoke() ?? Task.CompletedTask;

    private WatchFolderService? _watch;

    /// <summary>Watch folders (#121): their new and changed files wait in the "To review" tab, with a count in the sidebar.</summary>
    public void UseWatch(WatchFolderService watch)
    {
        _watch = watch;
        watch.Changed += (_, _) => RefreshPending();
        RefreshPending();
    }

    /// <summary>Opens a file in the import review (set by the main window).</summary>
    public Func<string, Task>? Review { get; set; }

    public ObservableCollection<WatchRow> Pending { get; } = [];

    public bool IsToReview => Filter == LibraryFilter.ToReview;

    /// <summary>The tab is there once watch folders are chosen (or files still wait).</summary>
    public bool ShowToReview => _watch is not null && (_watch.Folders.Count > 0 || Pending.Count > 0);

    [ObservableProperty]
    private string _toReviewText = "";

    /// <summary>What the last "Add all ready" did.</summary>
    [ObservableProperty]
    private string _addAllText = "";

    public string ReviewEmptyText => Pending.Count > 0 ? "" : _watch?.Folders.Count > 0 ? Strings.LibraryReviewEmpty : Strings.LibraryReviewNoFolders;

    [RelayCommand]
    private Task ReviewEntryAsync(WatchRow row) => Review?.Invoke(row.Path) ?? Task.CompletedTask;

    [RelayCommand]
    private Task DismissEntryAsync(WatchRow row) => _watch?.DismissAsync(row.Path) ?? Task.CompletedTask;

    [RelayCommand]
    private async Task AddAllReadyAsync()
    {
        if (_watch is null)
            return;
        var result = await _watch.AddAllReadyAsync();
        AddAllText = string.Format(CultureInfo.CurrentCulture, AddAllFormat, result.Added, result.NeedReview, result.Failed);
    }

    private void RefreshPending()
    {
        if (_watch is null)
            return;
        Pending.Clear();
        foreach (var entry in _watch.Pending)
            Pending.Add(new WatchRow(entry, _all.FirstOrDefault(e => e.Id == entry.LibraryItemId)?.Title));
        ToReviewText = string.Format(CultureInfo.CurrentCulture, ToReviewFormat, Pending.Count);
        Badge = Pending.Count;
        OnPropertyChanged(nameof(ShowToReview));
        OnPropertyChanged(nameof(ReviewEmptyText));
        if (!ShowToReview && IsToReview)
            Filter = LibraryFilter.All;
    }

    /// <summary>A listed item by id (its BPM goal for Perform, #40), or null.</summary>
    public LibraryEntry? Entry(int id) => _all.FirstOrDefault(e => e.Id == id);

    /// <summary>Shows the item (e.g. one just imported): refreshes and selects it.</summary>
    public async Task SelectAsync(int id)
    {
        await RefreshAsync();
        if (Items.FirstOrDefault(r => r.Id == id) is { } row)
            Selected = row;
    }
    public string PractiseTip { get; }
    public string PerformTip { get; }
    /// <summary>Export a section as a technique (#55): pick a section or bars, a title and a BPM goal.</summary>
    public string ExportTip { get; } = Strings.LibraryExportTip;

    /// <summary>The sections of the selected song and "the whole song", to fill the bars of the export (#55).</summary>
    [ObservableProperty]
    private IReadOnlyList<ExportChoice> _exportChoices = [];

    [ObservableProperty]
    private ExportChoice? _exportChoice;

    /// <summary>The written bars to export, 1-based.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportSectionCommand))]
    private decimal _exportFirstBar = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportSectionCommand))]
    private decimal _exportLastBar = 1;

    [ObservableProperty]
    private decimal _exportBarCount = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportSectionCommand))]
    private string _exportTitle = "";

    /// <summary>The BPM goal of the new technique; the song's tempo at the first bar to start with.</summary>
    [ObservableProperty]
    private decimal? _exportGoal;

    /// <summary>#80: what the last file export did ("Saved Spring.gp"), or why it failed; empty for another item.</summary>
    [ObservableProperty]
    private string _fileExportText = "";

    [ObservableProperty]
    private bool _fileExportFailed;

    /// <summary>The selected song as it is exported: with the item's title and artist (renaming changes only the library's row).</summary>
    private Song? ExportedSong => SelectedSong is { } song && Selected is { } row
        ? song with { Metadata = song.Metadata with { Title = row.Title, Artist = row.Entry.Artist } }
        : null;

    /// <summary>The file name the save dialog proposes: the title and the format's extension.</summary>
    public string? ExportFileName(Drumpilot.Notation.Export.ExportFormat format) =>
        ExportedSong is { } song ? Drumpilot.Notation.Export.SongExport.FileName(song, format) : null;

    /// <summary>Writes the selected song to a file of another program (#80): Guitar Pro or MIDI.</summary>
    public async Task ExportFileAsync(Drumpilot.Notation.Export.ExportFormat format, string path)
    {
        if (ExportedSong is not { } song)
            return;
        try
        {
            var data = await Task.Run(() => Drumpilot.Notation.Export.SongExport.Export(song, format));
            await File.WriteAllBytesAsync(path, data);
            (FileExportText, FileExportFailed) = (string.Format(CultureInfo.CurrentCulture, FileExportedFormat, Path.GetFileName(path)), false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (FileExportText, FileExportFailed) = (e.Message, true);
        }
    }

    private static readonly CompositeFormat FileExportedFormat = CompositeFormat.Parse(Strings.LibraryExportSaved);
    private static readonly CompositeFormat PrintOpenedFormat = CompositeFormat.Parse(Strings.LibraryPrintOpened);

    /// <summary>Where the sticking goes on paper: as in the notation settings (#178; set by the main window).</summary>
    public Func<Drumpilot.Notation.StickingPlacement> Sticking { get; set; } = () => Drumpilot.Notation.StickingPlacement.Below;

    /// <summary>The PDF file name the save dialog proposes.</summary>
    public string? PdfFileName => ExportedSong is { } song ? SheetExport.FileName(song) : null;

    /// <summary>The selected song's sheet music as a PDF (#178): A4 or Letter as the region has it.</summary>
    public async Task ExportPdfAsync(string path)
    {
        if (ExportedSong is not { } song)
            return;
        try
        {
            await File.WriteAllBytesAsync(path, await PdfAsync(song));
            (FileExportText, FileExportFailed) = (string.Format(CultureInfo.CurrentCulture, FileExportedFormat, Path.GetFileName(path)), false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (FileExportText, FileExportFailed) = (e.Message, true);
        }
    }

    /// <summary>
    /// Print… (#178): the sheet music as a PDF in the temporary folder, to open in the PDF viewer, which prints it through the Windows
    /// print dialog. Returns its path, or null if it could not be written.
    /// </summary>
    public async Task<string?> PreparePrintAsync()
    {
        if (ExportedSong is not { } song)
            return null;
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "Drumpilot", "Print");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, SheetExport.FileName(song));
            await File.WriteAllBytesAsync(path, await PdfAsync(song));
            (FileExportText, FileExportFailed) = (string.Format(CultureInfo.CurrentCulture, PrintOpenedFormat, Path.GetFileName(path)), false);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (FileExportText, FileExportFailed) = (e.Message, true);
            return null;
        }
    }

    private Task<byte[]> PdfAsync(Song song)
    {
        var sticking = Sticking();
        return Task.Run(() => SheetExport.Pdf(SheetExport.Layout(song, PaperSize.ForRegion(RegionInfo.CurrentRegion), sticking)));
    }

    partial void OnSelectedSongChanged(Song? value)
    {
        FileExportText = "";
        var whole = value is { Measures.Count: > 0 } s ? new ExportChoice(Strings.LibraryExportWholeSong, 1, s.Measures.Count) : null;
        ExportChoices = value is null ? []
            : [.. value.Sections.Select(x => new ExportChoice(x.Name, x.FirstMeasure + 1, x.LastMeasure + 1)), .. whole is null ? [] : new[] { whole }];
        ExportBarCount = Math.Max(1, value?.Measures.Count ?? 1);
        ExportChoice = ExportChoices.FirstOrDefault();
    }

    partial void OnExportChoiceChanged(ExportChoice? value)
    {
        if (value is null || SelectedSong is not { } song || Selected is not { } row)
            return;
        (ExportFirstBar, ExportLastBar) = (value.First, value.Last);
        ExportTitle = row.Title + " – " + value.Label;
        ExportGoal = (decimal)Math.Round(SongExcerpt.TempoAt(song, value.First - 1));
    }

    private bool CanExportSection() => SelectedSong is { Measures.Count: > 0 } && Selected is not null && !string.IsNullOrWhiteSpace(ExportTitle)
        && ExportFirstBar >= 1 && ExportLastBar >= ExportFirstBar;

    /// <summary>Creates the technique from the chosen bars of the selected song, linked to it, and selects it (#55).</summary>
    [RelayCommand(CanExecute = nameof(CanExportSection))]
    private async Task ExportSection()
    {
        if (SelectedSong is not { } song || Selected is not { } row)
            return;
        var (first, last) = ((int)ExportFirstBar - 1, Math.Min((int)ExportLastBar, song.Measures.Count) - 1);
        var excerpt = SongExcerpt.Of(song, first, last, ExportTitle.Trim());
        var id = await _library.AddExcerptAsync(excerpt, (double?)ExportGoal, new ExcerptOrigin(row.Id, first, last));
        if (Filter == LibraryFilter.Songs)
            Filter = LibraryFilter.All; // the new technique would be filtered out
        await SelectAsync(id);
    }

    /// <summary>"From Puppe · bars 5–8" for an exercise cut from a song (#55); empty otherwise.</summary>
    public string OriginText => Selected?.Entry.Origin is { } origin
        ? string.Format(CultureInfo.CurrentCulture, OriginFormat, Entry(origin.ItemId)?.Title ?? Strings.LibraryOriginDeleted, origin.FirstBar + 1, origin.LastBar + 1)
        : "";

    public bool HasOrigin => Selected?.Entry.Origin is not null;

    /// <summary>Shows the song an exercise was cut from (#55).</summary>
    [RelayCommand]
    private async Task OpenOrigin()
    {
        if (Selected?.Entry.Origin is { } origin && Entry(origin.ItemId) is not null)
        {
            if (Filter != LibraryFilter.All)
                Filter = LibraryFilter.All;
            await SelectAsync(origin.ItemId);
        }
    }
    /// <summary>The backup reminder (#88): "Your last backup was 34 days ago."; empty when none is due or it was put off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackupReminder))]
    private string _backupReminder = "";

    public bool HasBackupReminder => BackupReminder.Length > 0;

    /// <summary>Opens Settings → Library, where the backup is made (set by the main window).</summary>
    public Action? OpenBackup { get; set; }

    [RelayCommand]
    private void BackupNow() => OpenBackup?.Invoke();

    /// <summary>"Later": no reminder until the next start.</summary>
    [RelayCommand]
    private void PutOffBackup() => BackupReminder = "";

    /// <summary>The selected item's backing track (#63): its file name, or that it has none.</summary>
    public string BackingText => Selected?.Entry.Backing?.Name ?? Strings.BackingNone;

    public bool HasBacking => Selected?.Entry.Backing is not null;

    /// <summary>What went wrong attaching a file; empty otherwise.</summary>
    [ObservableProperty]
    private string _backingStatus = "";

    /// <summary>An imported item can play the drumless intro its file has (#142), with or without a backing track (#180).</summary>
    public bool HasIntroOption => Selected?.Entry.SourceFormat is not null;

    /// <summary>The drumless intro plays before the song (#142), with the band and the backing track if there is one.</summary>
    public bool PlayIntro
    {
        get => Selected?.Entry.Intro is not null;
        set
        {
            if (value != PlayIntro)
                _ = SetIntroAsync(value);
        }
    }

    /// <summary>"36 bars without drums play before the song.", or why there are none; empty when off.</summary>
    [ObservableProperty]
    private string _introText = "";

    private static string IntroTextOf(LibraryEntry? entry) =>
        entry?.Intro is { } intro ? IntroBars(intro.Measures.Count) : "";

    private static string IntroBars(int bars) => bars == 1 ? Strings.BackingIntroBar : string.Format(CultureInfo.CurrentCulture, IntroFormat, bars);

    /// <summary>The intro is being read or written: the song waits with its play view and alignment until it is ready.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PractiseCommand), nameof(PerformCommand), nameof(AlignCommand))]
    private bool _isChangingIntro;

    private async Task SetIntroAsync(bool play)
    {
        if (Selected is not { } row)
            return;
        IntroText = play ? Strings.BackingIntroReading : "";
        IsChangingIntro = true;
        int? bars;
        try
        {
            bars = await _library.SetIntroAsync(row.Id, play);
        }
        finally
        {
            IsChangingIntro = false;
        }
        IntroText = !play ? "" : bars > 0 ? IntroBars(bars.Value) : Strings.BackingIntroNone;
        OnPropertyChanged(nameof(PlayIntro));
    }

    /// <summary>Attaches an audio file as the backing track of the selected item (the view picks the file).</summary>
    public async Task AttachBackingAsync(string path)
    {
        if (Selected is not { } row)
            return;
        try
        {
            await _library.AttachBackingAsync(row.Id, path);
            BackingStatus = "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            BackingStatus = e.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasBacking))]
    private async Task RemoveBacking()
    {
        if (Selected is { } row)
            await _library.RemoveBackingAsync(row.Id);
    }

    private static readonly CompositeFormat DrumsRemovedFormat = CompositeFormat.Parse(Strings.DrumsRemoved);
    private static readonly CompositeFormat DrumsRemovingFormat = CompositeFormat.Parse(Strings.DrumsRemoving);
    private DrumRemovalService? _drumRemoval;

    /// <summary>Drum removal for backing tracks (#157); set by the main window.</summary>
    public void UseDrumRemoval(DrumRemovalService drumRemoval)
    {
        _drumRemoval = drumRemoval;
        drumRemoval.PropertyChanged += (_, _) => ShowDrums();
        drumRemoval.Finished += _ => ShowDrums();
        ShowDrums();
    }

    // The model that made the selected recording's drumless version, or null.
    private string? DrumlessModel => Selected?.Entry.Backing is { } backing ? _library.DrumlessOf(backing)?.Model : null;

    /// <summary>The drums of the selected song's recording are being removed now.</summary>
    public bool IsRemovingDrums => _drumRemoval?.ItemId is { } id && id == Selected?.Id;

    /// <summary>0–100 while <see cref="IsRemovingDrums"/>.</summary>
    public double DrumsProgress => IsRemovingDrums ? Math.Round(100 * _drumRemoval!.Progress) : 0;

    /// <summary>
    /// "The recording still has its drums.", "Drums removed (HTDemucs).", "Removing drums… 42 %" or why it failed (#157); empty
    /// without a backing track.
    /// </summary>
    public string DrumsText =>
        !HasBacking ? ""
        : IsRemovingDrums ? string.Format(CultureInfo.CurrentCulture, DrumsRemovingFormat, DrumsProgress)
        : _drumRemoval is { ErrorItemId: { } failed, Error: { Length: > 0 } error } && failed == Selected?.Id ? error
        : DrumlessModel is { } model ? string.Format(CultureInfo.CurrentCulture, DrumsRemovedFormat, ModelName(model))
        : Strings.DrumsInRecording;

    public bool DrumsFailed => _drumRemoval is { ErrorItemId: { } failed } && failed == Selected?.Id && !IsRemovingDrums;

    /// <summary>"Remove drums", or "Remove drums again" (e.g. with a better model) once they are.</summary>
    public string RemoveDrumsLabel => DrumlessModel is null ? Strings.DrumsRemove : Strings.DrumsRemoveAgain;

    /// <summary>Which model will run, or that another song is busy.</summary>
    public string RemoveDrumsTip =>
        _drumRemoval is { IsRunning: true } && !IsRemovingDrums ? Strings.DrumsBusy
        : _drumRemoval?.Settings is { ModelPath: not null, HighQuality: var high } ? (high ? Strings.DrumsRemoveTipDemucsHigh : Strings.DrumsRemoveTipDemucs)
        : Strings.DrumsRemoveTipSpleeter;

    public static string ModelName(string model) => model switch
    {
        Drumpilot.Audio.Stems.DrumModels.Own => Strings.DrumModelOwn,
        Drumpilot.Audio.Stems.DrumModels.DemucsHigh => Strings.DrumModelDemucsHigh,
        Drumpilot.Audio.Stems.DrumModels.Demucs => Strings.DrumModelDemucs,
        _ => Strings.DrumModelSpleeter,
    };

    private bool CanRemoveDrums() => HasBacking && _drumRemoval is { IsRunning: false };

    [RelayCommand(CanExecute = nameof(CanRemoveDrums))]
    private async Task RemoveDrums()
    {
        if (Selected is { } row && _drumRemoval is { } removal)
            await removal.RemoveDrumsAsync(row.Id);
    }

    [RelayCommand]
    private void CancelDrums() => _drumRemoval?.Cancel();

    /// <summary>#169: opens the alignment of a drumless file the user brought (a new file, or null for the one aligned before); set by the main window.</summary>
    public Func<int, string?, Task>? OpenDrumlessAlign { get; set; }

    /// <summary>The recording has a drumless version (made here or brought): it can be deleted.</summary>
    public bool HasDrumless => DrumlessModel is not null;

    /// <summary>The user brought a drumless file of their own for this recording (#169).</summary>
    public bool HasOwnDrumless => Selected?.Entry.Backing is { } backing && OperatingSystem.IsWindows()
        && Drumpilot.Audio.Stems.Drumless.Own(_library.MediaPath(backing.File)) is not null;

    /// <summary>"Use my own drumless file…": the view picks the file; the alignment page opens with it.</summary>
    public async Task UseOwnDrumlessAsync(string path)
    {
        if (Selected is { } row && OpenDrumlessAlign is { } open)
            await open(row.Id, path);
    }

    [RelayCommand]
    private async Task AlignOwnDrumless()
    {
        if (Selected is { } row && OpenDrumlessAlign is { } open)
            await open(row.Id, null);
    }

    /// <summary>Deletes every drumless version of the recording (made or brought); the drums play again.</summary>
    [RelayCommand]
    private async Task DeleteDrumless()
    {
        if (Selected is { } row)
            await _library.DeleteDrumlessAsync(row.Id);
        ShowDrums();
    }

    /// <summary>After the drumless alignment closed: the drums line shows what is there now.</summary>
    public void ShowDrumsAgain() => ShowDrums();

    private void ShowDrums()
    {
        OnPropertyChanged(nameof(IsRemovingDrums));
        OnPropertyChanged(nameof(DrumsProgress));
        OnPropertyChanged(nameof(DrumsText));
        OnPropertyChanged(nameof(DrumsFailed));
        OnPropertyChanged(nameof(RemoveDrumsLabel));
        OnPropertyChanged(nameof(HasDrumless));
        OnPropertyChanged(nameof(HasOwnDrumless));
        OnPropertyChanged(nameof(RemoveDrumsTip));
        RemoveDrumsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Opens the alignment of the selected item's backing track (#64); set by the main window.</summary>
    public Func<int, Task>? OpenAlign { get; set; }

    [RelayCommand(CanExecute = nameof(CanAlign))]
    private async Task Align()
    {
        if (Selected is { } row && OpenAlign is { } open)
            await open(row.Id);
    }

    /// <summary>Shows the selected item in the statistics (#60); set by the main window.</summary>
    public Func<int, Task>? ShowHistory { get; set; }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task History()
    {
        if (Selected is { } row && ShowHistory is { } show)
            await show(row.Id);
    }

    public ObservableCollection<LibraryRow> Items { get; } = [];
    public ObservableCollection<TagChip> Tags { get; } = [];

    public IReadOnlyList<LibrarySortOption> SortOptions { get; } =
        [new(false, Strings.LibrarySortChanged), new(true, Strings.LibrarySortTitle)];

    public IReadOnlyList<LibraryItemType> Types { get; } = [LibraryItemType.Technique, LibraryItemType.Song];

    [ObservableProperty]
    private LibrarySortOption _selectedSort;

    [ObservableProperty]
    private LibraryFilter _filter;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private string _allText = "";

    [ObservableProperty]
    private string _songsText = "";

    [ObservableProperty]
    private string _techniquesText = "";

    /// <summary>Shown instead of the table: the library is empty, or nothing matches.</summary>
    [ObservableProperty]
    private string _emptyText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(DeleteCommand), nameof(PractiseCommand), nameof(PerformCommand), nameof(HistoryCommand),
        nameof(ClearHistoryCommand))]
    private LibraryRow? _selected;

    /// <summary>The selected item has a practice history to clear (#210).</summary>
    public bool CanClearHistory => HistoryClearing.HasHistory(Selected?.Entry);

    /// <summary>Clears the selected item's practice history after asking (#210).</summary>
    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearHistory()
    {
        if (Selected is { } row)
            await HistoryClearing.ClearAsync(_dialogs, _library, row.Entry);
    }

    public bool HasSelection => Selected is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewSong))]
    [NotifyCanExecuteChangedFor(nameof(PractiseCommand), nameof(PerformCommand))]
    private Song? _selectedSong;

    /// <summary>The first bar of the selected item for the preview (mockup: one bar).</summary>
    public Song? PreviewSong => SelectedSong is { } s ? s with { Measures = [.. s.Measures.Take(1)], Sections = [] } : null;

    /// <summary>"GOAL" for techniques, "ORIG. TEMPO" for songs.</summary>
    public string TempoTileLabel =>
        (Selected?.IsTechnique ?? true ? Strings.LibraryGoalTile : Strings.LibraryOriginalTempo).ToUpper(CultureInfo.CurrentCulture);

    /// <summary>The best clean tempo of the selected item (#53), "—" before the pass rule held.</summary>
    public string BestCleanValue => Selected?.Entry.BestCleanBpm is { } best ? best.ToString("0.#", CultureInfo.CurrentCulture) + " BPM" : "—";

    public string TempoTileValue =>
        (Selected?.IsTechnique ?? true ? Selected?.Entry.BpmGoal : Selected?.Entry.OriginalTempo) is { } bpm
            ? $"{bpm.ToString("0.#", CultureInfo.CurrentCulture)} BPM"
            : "—";

    [ObservableProperty]
    private string _detailInfo = "";

    /// <summary>The tags of the selected item as chips (#161): × removes one, the box at the end adds one.</summary>
    public ObservableCollection<string> ItemTags { get; } = [];

    /// <summary>The library's tags the selected item does not have yet, most used first (#161).</summary>
    public ObservableCollection<TagSuggestion> TagSuggestions { get; } = [];

    private IReadOnlyList<TagSuggestion> _tagUse = [];

    /// <summary>Type of the selected item; changing it saves it.</summary>
    public LibraryItemType? SelectedType
    {
        get => Selected?.Entry.Type;
        set
        {
            if (Selected is { } row && value is { } type && type != row.Entry.Type)
                _ = _library.SetTypeAsync(row.Id, type);
        }
    }

    partial void OnSelectedSortChanged(LibrarySortOption value) => ApplyFilter();
    partial void OnFilterChanged(LibraryFilter value)
    {
        OnPropertyChanged(nameof(IsToReview));
        ApplyFilter();
    }
    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedChanged(LibraryRow? value)
    {
        OnPropertyChanged(nameof(SelectedType));
        OnPropertyChanged(nameof(TempoTileLabel));
        OnPropertyChanged(nameof(TempoTileValue));
        OnPropertyChanged(nameof(BestCleanValue));
        OnPropertyChanged(nameof(SessionsValue));
        OnPropertyChanged(nameof(SessionsTip));
        OnPropertyChanged(nameof(OriginText));
        OnPropertyChanged(nameof(HasOrigin));
        OnPropertyChanged(nameof(BackingText));
        OnPropertyChanged(nameof(HasBacking));
        OnPropertyChanged(nameof(HasIntroOption));
        OnPropertyChanged(nameof(PlayIntro));
        IntroText = IntroTextOf(value?.Entry);
        RemoveBackingCommand.NotifyCanExecuteChanged();
        AlignCommand.NotifyCanExecuteChanged();
        ShowDrums(); // #157
        BackingStatus = "";
        ShowItemTags();
        // Filling the fields from the item is not an edit: one field at a time would commit a mix of old and new values.
        _showing = true;
        TitleText = value?.Title ?? "";
        ArtistText = value?.Entry.Artist ?? "";
        GoalValue = value?.Entry.BpmGoal is { } goal ? (decimal)goal : null;
        var rule = value?.Entry.PassRule ?? PassRule.Default;
        (PassRuns, PassAccuracy, PassMaxMissed) = (rule.Runs, (decimal)Math.Round(rule.MinAccuracy * 100), rule.MaxMissed);
        SelectedStrictness = StrictnessChoices.First(c => c.Value == value?.Entry.Strictness);
        _showing = false;
        OnPropertyChanged(nameof(IsTechniqueSelected));
        _ = LoadDetailAsync(value);
    }

    /// <summary>Title and artist of the selected item; committed when the box loses focus (#39).</summary>
    [ObservableProperty]
    private string _titleText = "";

    [ObservableProperty]
    private string _artistText = "";

    partial void OnTitleTextChanged(string value) => CommitRename();
    partial void OnArtistTextChanged(string value) => CommitRename();

    private bool _showing;

    private void CommitRename()
    {
        if (_showing || Selected is not { } row || string.IsNullOrWhiteSpace(TitleText))
            return;
        var artist = string.IsNullOrWhiteSpace(ArtistText) ? null : ArtistText.Trim();
        if (TitleText.Trim() != row.Title || artist != row.Entry.Artist)
            _ = _library.RenameAsync(row.Id, TitleText, artist);
    }

    public bool IsTechniqueSelected => Selected?.IsTechnique == true;

    /// <summary>The BPM goal of a technique (#39); empty = none.</summary>
    [ObservableProperty]
    private decimal? _goalValue;

    partial void OnGoalValueChanged(decimal? value)
    {
        if (!_showing && Selected is { IsTechnique: true } row && (double?)value != row.Entry.BpmGoal)
            _ = _library.SetBpmGoalAsync(row.Id, (double?)value);
    }

    /// <summary>The pass rule of the selected technique (#52): clean runs in a row, accuracy in %, missed notes at most.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PassRuleText))]
    private decimal _passRuns = 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PassRuleText))]
    private decimal _passAccuracy = 90;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PassRuleText))]
    private decimal _passMaxMissed;

    partial void OnPassRunsChanged(decimal value) => CommitPassRule();
    partial void OnPassAccuracyChanged(decimal value) => CommitPassRule();
    partial void OnPassMaxMissedChanged(decimal value) => CommitPassRule();


    private void CommitPassRule()
    {
        if (_showing || Selected is not { IsTechnique: true } row)
            return;
        var rule = new PassRule((int)PassRuns, (double)PassAccuracy / 100, (int)PassMaxMissed);
        if (rule != row.Entry.PassRule)
            _ = _library.SetPassRuleAsync(row.Id, rule == PassRule.Default ? null : rule);
    }

    /// <summary>"Pass rule: ≥ 90 % · at most 0 missed · 3 runs in a row" for the selected technique (#52).</summary>
    public string PassRuleText => string.Format(CultureInfo.CurrentCulture, PassRuleFormat, PassAccuracy, PassMaxMissed, PassRuns);

    /// <summary>The choices of an exercise's strictness (#52, mockup 06): its practice type's default, lenient or strict.</summary>
    public IReadOnlyList<StrictnessChoice> StrictnessChoices { get; } =
    [
        new(null, Strings.LibraryStrictnessByType), new(Strictness.Lenient, Strings.PlayLenient), new(Strictness.Strict, Strings.PlayStrict),
    ];

    [ObservableProperty]
    private StrictnessChoice? _selectedStrictness;

    partial void OnSelectedStrictnessChanged(StrictnessChoice? value)
    {
        if (!_showing && value is not null && Selected is { } row && value.Value != row.Entry.Strictness)
            _ = _library.SetStrictnessAsync(row.Id, value.Value);
    }

    /// <summary>F2 / Ctrl+F: the view moves the focus to the title or the search box.</summary>
    public event EventHandler<string>? FocusRequested;

    /// <summary>The days the selected item was practised (#57).</summary>
    public int SessionsValue => Selected?.Entry.Practice?.Days ?? 0;

    /// <summary>"Days practised · 12 runs in all".</summary>
    public string SessionsTip => string.Format(CultureInfo.CurrentCulture, SessionsTipFormat, Selected?.Entry.Practice?.Runs ?? 0);

    /// <summary>
    /// Adds a tag to the selected item (#161). Case does not count: a tag the library already has keeps its spelling, and one the
    /// item has is not added twice. Returns false when nothing was added.
    /// </summary>
    public bool AddTag(string? name)
    {
        name = name?.Trim() ?? "";
        if (Selected is not { } row || name.Length == 0 || ItemTags.Contains(name, StringComparer.OrdinalIgnoreCase))
            return false;
        ItemTags.Add(_tagUse.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))?.Name ?? name);
        SaveItemTags(row);
        return true;
    }

    [RelayCommand]
    private void RemoveTag(string name)
    {
        if (Selected is { } row && ItemTags.Remove(name))
            SaveItemTags(row);
    }

    /// <summary>Backspace in the empty add box removes the last chip (#161).</summary>
    public void RemoveLastTag()
    {
        if (ItemTags.Count > 0)
            RemoveTag(ItemTags[^1]);
    }

    private void SaveItemTags(LibraryRow row)
    {
        ShowSuggestions();
        _ = _library.SetTagsAsync(row.Id, [.. ItemTags]);
    }

    private void ShowItemTags()
    {
        ItemTags.Clear();
        foreach (var tag in Selected?.Entry.Tags ?? [])
            ItemTags.Add(tag);
        ShowSuggestions();
    }

    private void ShowSuggestions()
    {
        TagSuggestions.Clear();
        foreach (var tag in _tagUse.Where(t => !ItemTags.Contains(t.Name, StringComparer.OrdinalIgnoreCase)))
            TagSuggestions.Add(tag);
    }

    [RelayCommand]
    private void SetFilter(LibraryFilter filter) => Filter = filter;

    [RelayCommand]
    private void ToggleTag(TagChip chip)
    {
        chip.IsOn = !chip.IsOn;
        ApplyFilter();
    }

    [RelayCommand]
    private async Task NewExercise() => await _openInEditor(null);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task Edit() => Selected is { } row ? _openInEditor(row.Id) : Task.CompletedTask;

    /// <summary>Opens the selected item in the play view (#22).</summary>
    [RelayCommand(CanExecute = nameof(CanPractise))]
    private void Practise()
    {
        if (Selected is { } row && SelectedSong is { } song)
            _practise?.Invoke(song, row.Title, row.Entry.Type);
    }

    private bool CanPractise() => _practise is not null && Selected is not null && SelectedSong is not null && !IsChangingIntro;

    private bool CanAlign() => HasBacking && !IsChangingIntro;

    /// <summary>Switches the opened play view to Perform (#40); set by the main window.</summary>
    public Action? StartPerform { get; set; }

    /// <summary>Performs the selected item: the play view opens in Perform (#40).</summary>
    [RelayCommand(CanExecute = nameof(CanPractise))]
    private void Perform()
    {
        Practise();
        StartPerform?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Delete()
    {
        if (Selected is not { } row)
            return;
        var choice = await _dialogs.AskAsync(new DialogRequest(Strings.DialogDeleteTitle,
            string.Format(CultureInfo.CurrentCulture, DeleteFormat, row.Title), Strings.LibraryDelete, null, Strings.DialogCancel));
        if (choice == DialogChoice.Primary)
            await _library.DeleteAsync(row.Id);
    }

    /// <summary>Library calls in flight (list or detail); the dev bridge waits for them before a screenshot.</summary>
    public bool IsLoading => _loading > 0;

    private int _loading;

    private int _refreshVersion;
    private int _shownVersion;

    public async Task RefreshAsync()
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        // Loading until the rows are shown, not only until the list came: whoever waits for the page (dev bridge, tests) sees it whole.
        Interlocked.Increment(ref _loading);
        try
        {
            IReadOnlyList<LibraryEntry> all = [.. (await _library.ListAsync()).Where(e => !e.IsBundled)]; // the starter courses keep theirs (#56)
            // A list older than the one shown is dropped. Without a UI thread (tests) two refreshes can finish at once: the lock keeps the rows whole.
            lock (Items)
            {
                if (version < _shownVersion)
                    return;
                _shownVersion = version;
                _all = all;
                var known = Tags.ToDictionary(t => t.Name, t => t.IsOn, StringComparer.OrdinalIgnoreCase);
                Tags.Clear();
                _tagUse = [.. _all.SelectMany(e => e.Tags).GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g => new TagSuggestion(g.Key, g.Count()))];
                foreach (var tag in _tagUse)
                    Tags.Add(new TagChip(tag.Name) { IsOn = known.GetValueOrDefault(tag.Name) });
                ShowSuggestions();
                ApplyFilter();
                RefreshPending(); // changed files name their item
            }
        }
        finally
        {
            Interlocked.Decrement(ref _loading);
        }
    }

    private void ApplyFilter()
    {
        var selectedId = Selected?.Id;
        AllText = string.Format(CultureInfo.CurrentCulture, AllFormat, _all.Count);
        SongsText = string.Format(CultureInfo.CurrentCulture, SongsFormat, _all.Count(e => e.Type == LibraryItemType.Song));
        TechniquesText = string.Format(CultureInfo.CurrentCulture, TechniquesFormat, _all.Count(e => e.Type == LibraryItemType.Technique));

        var on = Tags.Where(t => t.IsOn).Select(t => t.Name).ToList();
        var search = SearchText.Trim();
        var rows = _all
            .Where(e => Filter switch
            {
                LibraryFilter.Songs => e.Type == LibraryItemType.Song,
                LibraryFilter.Techniques => e.Type == LibraryItemType.Technique,
                LibraryFilter.ToReview => false,
                _ => true,
            })
            .Where(e => on.All(tag => e.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
            .Where(e => search.Length == 0
                        || e.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                        || (e.Artist?.Contains(search, StringComparison.CurrentCultureIgnoreCase) ?? false)
                        || e.Tags.Any(t => t.Contains(search, StringComparison.CurrentCultureIgnoreCase)));
        rows = SelectedSort.ByTitle ? rows.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase) : rows.OrderByDescending(e => e.UpdatedAt);

        Items.Clear();
        foreach (var e in rows)
            Items.Add(new LibraryRow(e));
        EmptyText = _all.Count == 0 ? Strings.LibraryEmpty : Items.Count == 0 ? Strings.LibraryNoMatch : "";
        Selected = Items.FirstOrDefault(r => r.Id == selectedId) ?? Items.FirstOrDefault();
    }

    private async Task LoadDetailAsync(LibraryRow? row)
    {
        var version = ++_detailVersion;
        if (row is null)
        {
            SelectedSong = null;
            DetailInfo = "";
            return;
        }
        Song? song;
        Interlocked.Increment(ref _loading);
        try
        {
            song = await _library.LoadAsync(row.Id);
        }
        finally
        {
            Interlocked.Decrement(ref _loading);
        }
        if (version != _detailVersion)
            return; // another item was selected meanwhile
        SelectedSong = song;
        var info = song is null ? "" : string.Format(CultureInfo.CurrentCulture, InfoFormat, song.Measures[0].TimeSignature, song.Measures.Count);
        DetailInfo = row.Entry.Tags.Count == 0 ? info : $"{info} · {string.Join(", ", row.Entry.Tags)}";
    }
}
