using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Audio;

namespace Drumpilot.App.ViewModels;

public abstract class PageViewModel(string title, CommandScope scope = CommandScope.Global) : ObservableObject
{
    public string Title { get; } = title;

    /// <summary>Which shortcuts are active while this page is shown.</summary>
    public CommandScope Scope { get; } = scope;

    private int _badge;

    /// <summary>A count shown next to the page in the sidebar (files to review, #121); 0 = none.</summary>
    public int Badge
    {
        get => _badge;
        set
        {
            if (SetProperty(ref _badge, value))
                OnPropertyChanged(nameof(HasBadge));
        }
    }

    public bool HasBadge => Badge > 0;
}

/// <summary>Page that is implemented in a later milestone.</summary>
public sealed class PlaceholderPageViewModel(string title, string description, string milestone, CommandScope scope = CommandScope.Global)
    : PageViewModel(title, scope)
{
    private static readonly CompositeFormat ComingInFormat = CompositeFormat.Parse(Strings.ComingInMilestone);

    public string Description { get; } = description;
    public string ComingIn { get; } = string.Format(CultureInfo.CurrentCulture, ComingInFormat, milestone);
}

public sealed record NavigationItem(string Icon, PageViewModel Page, AppCommand? Command)
{
    public string Title => Page.Title;
    public string ToolTip => Command?.TitleWithGesture ?? Page.Title;

    /// <summary>Docked at the bottom of the sidebar, below Settings (Help and About, #171, #172).</summary>
    public bool AtBottom { get; init; }

    public Avalonia.Controls.Dock Dock => AtBottom ? Avalonia.Controls.Dock.Bottom : Avalonia.Controls.Dock.Top;
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    public MainWindowViewModel(SettingsPageViewModel settings, CommandRegistry commands, LibraryService library)
    {
        Commands = commands;
        Settings = settings;
        LibraryService = library;
        settings.Mapping.Dialogs = Dialog;
        Editor = new EditorPageViewModel(commands, settings.Notation, library, Dialog, settings.AudioService,
            (song, title, type) => OpenPlay(song, title, type, Editor!.LibraryItemId is { } id ? Library!.Entry(id) is { } entry ? PlayItem.From(entry) : new PlayItem(id, null) : null));
        Editor.UseKit(settings.MidiService, a => Avalonia.Threading.Dispatcher.UIThread.Post(a));
        Editor.IsCurrent = () => CurrentPage == Editor;
        Editor.Voices = settings.KitVoices;
        Library = new LibraryPageViewModel(commands, library, Dialog, OpenInEditorAsync,
            (song, title, type) => OpenPlay(song, title, type, Library!.Selected is { } row ? PlayItem.From(row.Entry) : null));
        Library.Import = ImportFileAsync;
        Library.Sticking = () => settings.Notation.Sticking; // #178: on paper as on screen
        _importService = new ImportService(library);
        Import = new ImportPageViewModel(commands, _importService, settings.AudioService, () => IsImportOpen = false,
            (song, title, type) => { IsImportOpen = false; OpenPlay(song, title, type); }, id => Library.SelectAsync(id));
        // Watch folders (#121): checked at start and watched while the app runs; their files wait in the library to review.
        Watch = new WatchFolderService(library, _importService, settings.Store);
        settings.WatchFolders = new WatchFoldersViewModel(Watch);
        Library.UseWatch(Watch);
        Library.Review = path => OpenImportAsync(path);
        Library.StartPerform = () => Play!.PerformCommand.Execute(null); // the play view is created below; this runs later
        _ = Watch.StartAsync();
        Play = new PlayPageViewModel(commands, settings.AudioService, settings.Playback, settings.Notation, settings.MidiService, settings.Difficulty, ClosePlay,
            () => NavigateToSettings(), () => IsPlayPoppedOut = !IsPlayPoppedOut);
        Play.RecordPerform = async (id, grade, score) => await library.RecordPerformAsync(id, grade, score);
        Play.SaveItemStrictness = async (id, strictness) => await library.SetStrictnessAsync(id, strictness);
        Play.RecordClean = async (id, bpm) => await library.RecordCleanTempoAsync(id, bpm);
        Play.RecordRun = async run => await library.RecordRunAsync(run); // #57
        Play.LoadRuns = id => library.RunsAsync(id); // #113: the preset suggestion
        // Courses (#54): an exercise opens in the play view from its best clean tempo, or in Perform at its goal tempo.
        Courses = new CoursesPageViewModel(commands, library, Dialog, (song, entry, bpm, perform) =>
        {
            OpenPlay(song, entry.Title, entry.Type, PlayItem.From(entry));
            if (bpm is { } start)
                Play.Bpm = Math.Clamp(start, PlayPageViewModel.MinBpm, PlayPageViewModel.MaxBpm);
            if (perform)
                Play.PerformCommand.Execute(null);
        });
        // Statistics (#60); the library's "History" shows one item there.
        // Backing track alignment (#64): from the library's Backing section, in place of the library while open.
        Align = new AlignPageViewModel(commands, library, Dialog, settings.AudioService, () => IsAlignOpen = false)
        {
            ToleranceMs = () => settings.Playback.AutoAlignToleranceMs, // #180: Settings → Audio
        };
        // #169: the user's own drumless file, lined up with the recording; from the library's drum removal menu.
        DrumlessAlign = new DrumlessAlignPageViewModel(commands, settings.AudioService, _ =>
        {
            IsDrumlessAlignOpen = false;
            Library!.ShowDrumsAgain();
        });
        Library.OpenDrumlessAlign = async (id, file) =>
        {
            if (await library.FindAsync(id) is not { Backing: { } backing } entry || !OperatingSystem.IsWindows())
                return;
            var recording = library.MediaPath(backing.File);
            string? source;
            try
            {
                source = file is null ? Drumpilot.Audio.Stems.Drumless.Own(recording)?.SourcePath : Drumpilot.Audio.Stems.Drumless.AttachOwn(recording, file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Library!.BackingStatus = e.Message;
                return;
            }
            if (source is null)
                return;
            var own = Drumpilot.Audio.Stems.Drumless.Own(recording)!;
            if (IsPlayOpen)
                ClosePlay();
            Play.Audio.Stop();
            Play.Audio.UseMix(null); // the files as they are
            _mixItem = null;
            IsDrumlessAlignOpen = true;
            try
            {
                await DrumlessAlign.OpenAsync(recording, source, entry.Title + " · " + own.Name, file is null ? own.OffsetMs : null, isNew: file is not null);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Library!.BackingStatus = e.Message; // #235: the page closed itself
            }
        };
        Align.Mixer = new MixerViewModel(settings.Playback, settings.AudioService); // #147
        Library.OpenAlign = async id =>
        {
            if (await library.FindAsync(id) is not { Backing: { } backing } entry || await library.LoadAsync(id) is not { } song)
                return;
            if (backing.Intro is { } intro)
                song = SongIntro.Prepend(song, intro); // #142
            if (backing is { Intro: not null, Anchors.Count: 0, OffsetMs: < 0 })
                backing = backing with { OffsetMs = 0 }; // #146: bar 1 of the intro with the recording's start, until it is aligned
            if (IsPlayOpen)
                ClosePlay();
            // #147: the song's own mix (#66), saved with it like in the play view.
            _mixItem = id;
            settings.AudioService.UseMix(_mixes.GetValueOrDefault(id) ?? entry.Mix ?? settings.AudioService.DefaultMix());
            IsAlignOpen = true;
            await Align.OpenAsync(id, song, backing);
        };
        settings.AudioService.MixChanged += (_, mix) => SaveMixSoon(mix);
        // #159: the editor shows and uses the song's mix too (one mix per song), so a drum muted in practice is visible there.
        Editor.Mixer = new MixerViewModel(settings.Playback, settings.AudioService);
        Editor.LibraryItemChanged += UseEditorMix;
        // #157: drum removal for backing tracks, one song at a time; it goes on when the library is left.
        DrumRemoval = new DrumRemovalService(library, settings.Store);
        Editor.DrumRemoval = DrumRemoval; // #158: the editor can remove the drums of its recording too
        Library.UseDrumRemoval(DrumRemoval);
        Statistics = new StatisticsPageViewModel(library);
        Statistics.LiveRun = () => Play.LiveRun; // the practice time counts on while playing
        Library.ShowHistory = async id =>
        {
            await Statistics.ShowItemAsync(id);
            Navigate(4);
        };
        // Backup and restore (#88): the library reminds when the last backup is too old.
        settings.Backup = new BackupViewModel(settings.Store, Dialog, Path.GetDirectoryName(Path.GetFullPath(library.DatabasePath))!);
        settings.Backup.BackupMade += (_, _) => Library.BackupReminder = "";
        Library.OpenBackup = () =>
        {
            NavigateToSettings();
            Settings.SelectedTab = SettingsTab.Library;
        };
        Courses.ShowInLibrary = async id =>
        {
            await Library.SelectAsync(id);
            Navigate(1);
        };
        // #148: the free-play metronome sits between Statistics and Settings; Ctrl+1 … Ctrl+5 stay with their pages, it gets Ctrl+6.
        Metronome = new MetronomePageViewModel(settings.AudioService, settings.Store, commands);
        (string Icon, PageViewModel Page, int Number)[] pages =
        [
            ("▦", Library, 1),
            ("↗", Courses, 2),
            ("✎", Editor, 3),
            ("▤", Statistics, 4),
            ("♩", Metronome, 6),
            ("⚙", settings, 5),
        ];
        Items = [];
        foreach (var (icon, page, number) in pages)
        {
            var command = commands.Register($"navigate.{number}", page.Title, $"Ctrl+D{number}", CommandScope.Global, () => NavigateTo(page));
            Items.Add(new NavigationItem(icon, page, command));
        }
        // #172: About at the bottom of the sidebar.
        About = new AboutPageViewModel(
            () => settings.Store.Load().Audio.Driver ?? Audio.AudioOutputSettings.WindowsDefault,
            () => settings.MidiService.OpenPort ?? Strings.AboutNoMidi,
            CopyToClipboardAsync);
        Items.Add(new NavigationItem("ⓘ", About, null) { AtBottom = true });
        // #171: Help above About; F1 opens the topic of the view in the browser, the shortcuts moved to Shift+F1 (and "?").
        Help = new HelpPageViewModel(HelpTopics.All, id => OpenHelp(id));
        var help = commands.Register("app.help", Strings.CommandHelp, "F1", CommandScope.Global, OpenHelpForCurrentView);
        Items.Add(new NavigationItem("?", Help, help) { AtBottom = true });
        commands.Register("app.settings", Strings.CommandOpenSettings, "Ctrl+OemComma", CommandScope.Global, NavigateToSettings);
        commands.Register("app.cheatSheet", Strings.CommandCheatSheet, "Shift+F1", CommandScope.Global, ToggleCheatSheet);
        commands.Register("app.import", Strings.CommandImport, "Ctrl+O", CommandScope.Global, () => _ = ImportFileAsync());
        commands.Register("settings.back", Strings.CommandSettingsBack, "Escape", CommandScope.Settings, settings.Escape);
        settings.ReturnToPlay = () =>
        {
            SelectedItem = _behindPlay ?? SelectedItem; // leaving the play view later lands where it was opened from
            settings.CanReturnToPlay = false;
            IsPlayOpen = true; // the play view kept its song, position, tempo and coloured notes
            UsePlayMix(); // #166: and its song's mix again (the settings had the default volumes)
        };
        Preparation = new PreparationViewModel(settings.AudioService, settings.AudioService.Stop, OpenAudioSettings);
        Play.Preparation = new PreparationViewModel(settings.AudioService, Play.CancelPreparing, OpenAudioSettings);
        _selectedItem = Items[0];
    }

    private void OpenAudioSettings()
    {
        NavigateToSettings();
        Settings.SelectedTab = SettingsTab.Audio;
    }

    /// <summary>What Play waits for (#234) on every page but the play view, which has its own card.</summary>
    public PreparationViewModel Preparation { get; }

    private readonly ImportService _importService;

    /// <summary>The watch folders (#121).</summary>
    public WatchFolderService Watch { get; }

    // The page behind the play view while the settings opened from it are shown (#117).
    private NavigationItem? _behindPlay;

    public CommandRegistry Commands { get; }
    public ObservableCollection<NavigationItem> Items { get; }

    /// <summary>The question overlay (unsaved changes, delete confirmation).</summary>
    public DialogHost Dialog { get; } = new();

    public SettingsPageViewModel Settings { get; }
    public LibraryService LibraryService { get; }
    public EditorPageViewModel Editor { get; }
    public LibraryPageViewModel Library { get; }

    /// <summary>Removes the drums from backing tracks (#157).</summary>
    public DrumRemovalService DrumRemoval { get; }

    /// <summary>Courses (#54, mockup 06).</summary>
    public CoursesPageViewModel Courses { get; }

    /// <summary>Statistics (#60, mockup 11).</summary>
    public StatisticsPageViewModel Statistics { get; }

    /// <summary>The play view (#22): over the whole window, or in its own window on a second monitor.</summary>
    public PlayPageViewModel Play { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(ActiveScope), nameof(CheatSheet), nameof(ShowPlayInWindow))]
    private bool _isPlayOpen;

    // #209: where you practise, the notated drums follow the song's mix or the setting (off by default); elsewhere they play.
    partial void OnIsPlayOpenChanged(bool value) => Settings.AudioService.IsPracticing = value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(ActiveScope), nameof(CheatSheet), nameof(ShowPlayInWindow))]
    private bool _isPlayPoppedOut;

    /// <summary>The play view fills the main window (no sidebar, as in mockup 01).</summary>
    public bool ShowPlayInWindow => IsPlayOpen && !IsPlayPoppedOut;

    /// <param name="item">The library item played (Perform grades are stored with it, #40); null for a song that is not stored.</param>
    public void OpenPlay(Song song, string title, Drumpilot.Data.LibraryItemType? type, PlayItem? item = null)
    {
        Play.BackText = SelectedItem.Page.Title; // the play view and its summary go back there
        // #64: a song with an aligned backing track plays at the tempo of its recording (click, drums, band and judging follow it).
        var entry = item is { } it ? Library.Entry(it.Id) : null;
        var backing = entry?.Backing;
        if (backing is { Intro: not null, Anchors.Count: 0, OffsetMs: < 0 })
            backing = backing with { OffsetMs = 0 }; // #146: as on the alignment page
        if (entry?.Intro is { } intro)
            song = SongIntro.Prepend(song, intro); // #142: the drumless intro plays again, with or without a backing track (#180)
        var alignment = backing is null ? null : BackingAlignment.Of(new Timeline(song), backing.Anchors, backing.OffsetMs, backing.Speed);
        if (alignment?.Tempo is { } tempo)
            song = song with { PlayedTempo = tempo };
        _playItem = item?.Id;
        UsePlayMix();
        Play.Open(song, title, type, item);
        IsPlayOpen = true;
        _ = Play.ConnectKitAsync();
        LoadArrangement(item?.Id, alignment?.OffsetMs);
    }

    /// <summary>
    /// #159: the mix that plays outside the play view and the alignment page: in the editor its library song's own mix (one mix per
    /// song, shown in the editor's mixer), elsewhere and for a song that is not stored the default volumes.
    /// </summary>
    private void UseEditorMix()
    {
        var inEditor = SelectedItem?.Page == Editor && !IsPlayOpen && !IsAlignOpen && !IsDrumlessAlignOpen;
        Editor.IsActiveBacking = inEditor;
        Play.Audio.BackingPart = inEditor ? Editor.BackingPart : BackingPart.Mix; // #158: the editor's switch only while it is in use
        if (inEditor)
            _ = Editor.LoadBackingAsync(); // #158: its song's recording
        if (IsPlayOpen || IsAlignOpen || IsDrumlessAlignOpen)
            return; // they have their own song
        var id = inEditor ? Editor.LibraryItemId : null;
        if (id == _mixItem && (id is not null || Play.Audio.Mix is null))
            return;
        _mixItem = id;
        Play.Audio.UseMix(id is { } item ? _mixes.GetValueOrDefault(item) ?? Library.Entry(item)?.Mix ?? Play.Audio.DefaultMix() : null);
    }

    private int? _mixItem;
    private int? _playItem; // the library item the play view plays (null: a song outside the library)

    // The play view's sound (#66, #158, #166): its library song's own mix (the default volumes for other songs), the recording as
    // the mix has it (the editor's switch is the editor's). On opening it and on the way back from the settings, which leave it.
    private void UsePlayMix()
    {
        Play.Audio.BackingPart = BackingPart.Mix;
        Editor.IsActiveBacking = false;
        _mixItem = _playItem;
        Play.Audio.UseMix(_playItem is { } id ? _mixes.GetValueOrDefault(id) ?? Library.Entry(id)?.Mix ?? Play.Audio.DefaultMix() : null);
    }
    private readonly Dictionary<int, Drumpilot.Data.SongMix> _mixes = []; // saved mixes, newer than the library's rows
    private int _mixVersion;

    // A change in the mixer is saved with the song after a moment (a slider sends many).
    private async void SaveMixSoon(Drumpilot.Data.SongMix mix)
    {
        if (_mixItem is not { } id)
            return;
        _mixes[id] = mix;
        var version = ++_mixVersion;
        await Task.Delay(400);
        if (version != _mixVersion)
            return;
        try
        {
            await LibraryService.SetMixAsync(id, mix);
        }
        catch (Exception e) when (e is System.Data.Common.DbException || e.InnerException is System.Data.Common.DbException)
        {
            // The mix is a convenience: the song plays on with it, it is just not kept (e.g. the database went away).
        }
    }

    // #62: an imported song's other instruments play along, read again from its stored file (in the background); #63: its backing track.
    // Playing it waits for what is heard of them (#234).
    private void LoadArrangement(int? itemId, double? offsetMs)
    {
        if (Play.Song is not { } song)
            return;
        Play.Audio.SetArrangement(null, null);
        Play.Audio.SongComing(song, LookUpBackingAsync(song, itemId, offsetMs), LoadBandAsync(song, itemId));
    }

    // The play view has this song: shown, or behind the settings opened from it (it comes back with what was loaded meanwhile).
    private bool IsPlaySong(Song song) => ReferenceEquals(Play.Song, song) && (IsPlayOpen || Settings.CanReturnToPlay);

    private async Task LookUpBackingAsync(Song song, int? itemId, double? offsetMs)
    {
        var entry = itemId is { } item ? await LibraryService.FindAsync(item) : null;
        if (!IsPlaySong(song))
            return; // another song was opened, or the view closed, meanwhile
        _ = Play.Audio.SetBackingAsync(entry?.Backing is { } backing ? LibraryService.MediaPath(backing.File) : null, song, offsetMs ?? entry?.Backing?.OffsetMs ?? 0,
            entry?.Backing is { } withDrums ? LibraryService.DrumlessOf(withDrums)?.Path : null); // #157
    }

    private async Task LoadBandAsync(Song song, int? itemId)
    {
        if (itemId is not { } id || await LibraryService.SourceAsync(id) is not { } source)
            return;
        var arrangement = await Task.Run(() => Drumpilot.Notation.Import.Arrangement.Read(source.Data, source.FileName));
        if (IsPlaySong(song))
            Play.Audio.SetArrangement(arrangement, song);
    }

    public void ClosePlay()
    {
        Play.Audio.Stop();
        IsPlayOpen = false;
        IsPlayPoppedOut = false;
        UseEditorMix(); // back in the editor: its song's mix (#159); elsewhere the default volumes
    }

    /// <summary>The import review (#38), shown in place of the page while open.</summary>
    public ImportPageViewModel Import { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(ActiveScope), nameof(CheatSheet))]
    private bool _isImportOpen;

    /// <summary>The backing track alignment (#64), shown in place of the library while open.</summary>
    public AlignPageViewModel Align { get; }

    /// <summary>Lines up the user's own drumless file with the recording (#169), shown in place of the library while open.</summary>
    public DrumlessAlignPageViewModel DrumlessAlign { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(ActiveScope), nameof(CheatSheet))]
    private bool _isDrumlessAlignOpen;

    partial void OnIsDrumlessAlignOpenChanged(bool value)
    {
        if (!value)
            UseEditorMix(); // back to the default volumes (or the editor's song) and the song mix's drum level
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(ActiveScope), nameof(CheatSheet))]
    private bool _isAlignOpen;

    partial void OnIsAlignOpenChanged(bool value)
    {
        if (value)
        {
            Play.Audio.BackingPart = BackingPart.Mix; // #158: the editor's switch is the editor's
            Editor.IsActiveBacking = false;
            return;
        }
        UseEditorMix(); // #147: the default volumes again outside the song (#159: the edited song's mix in the editor)
    }

    /// <summary>Shows the open-file dialog (set by the main window); returns the chosen path or null.</summary>
    public Func<Task<string?>>? PickImportFile { get; set; }

    /// <summary>Import… (Ctrl+O, the library's Import button): choose a file, read it, show the review (#32, #38).</summary>
    public async Task ImportFileAsync()
    {
        if (PickImportFile is null || await PickImportFile() is not { } path)
            return;
        await OpenImportAsync(path);
    }

    /// <summary>Opens a file in the review (#38); <paramref name="askOnError"/> false leaves errors to the caller (the dev bridge).</summary>
    public async Task<ImportResult> OpenImportAsync(string path, bool askOnError = true)
    {
        var result = await _importService.OpenAsync(path);
        if (!result.IsOk)
        {
            if (askOnError && await Dialog.AskAsync(new DialogRequest(Strings.ImportFailedTitle, result.Error!, Strings.ImportChooseAnother, null, Strings.DialogCancel)) == DialogChoice.Primary)
                await ImportFileAsync();
            return result;
        }
        if (ShowPlayInWindow)
            ClosePlay();
        // A changed file of a watch folder can update the item it was imported as (#121), if that item still exists.
        UpdateTarget? update = null;
        if (Watch.Find(path) is { IsChanged: true, LibraryItemId: { } id } && await LibraryService.FindAsync(id) is { } item)
            update = new UpdateTarget(item, (await LibraryService.LoadAsync(id))?.Measures.Count ?? 0);
        Import.Load(result, update);
        SelectedItem = Items[0]; // the library is behind the review (mockup 07)
        IsImportOpen = true;
        return result;
    }

    /// <summary>Opens a library item (or a new exercise) in the editor; false if the user kept the unsaved editor content.</summary>
    public async Task<bool> OpenInEditorAsync(int? itemId)
    {
        if (!await Editor.OpenAsync(itemId))
            return false;
        SelectedItem = Items.First(i => i.Page == Editor);
        return true;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPage), nameof(ActiveScope), nameof(CheatSheet))]
    private NavigationItem _selectedItem;

    public PageViewModel CurrentPage => ShowPlayInWindow ? Play : IsImportOpen ? Import : IsDrumlessAlignOpen ? DrumlessAlign : IsAlignOpen ? Align : SelectedItem.Page;
    public CommandScope ActiveScope => CurrentPage.Scope;

    [ObservableProperty]
    private bool _isCheatSheetOpen;

    /// <summary>Shortcuts of the current view, for the cheat-sheet overlay (F1 / ?).</summary>
    public IReadOnlyList<AppCommand> CheatSheet => Commands.ForScope(ActiveScope).OrderBy(c => c.Scope != CommandScope.Global).ToList();

    public void ToggleCheatSheet() => IsCheatSheetOpen = !IsCheatSheetOpen;

    // Views register their own commands after construction, so the list is rebuilt whenever the overlay opens.
    partial void OnIsCheatSheetOpenChanged(bool value) => OnPropertyChanged(nameof(CheatSheet));

    // The audio driver is only opened when the settings are looked at (#18).
    partial void OnSelectedItemChanged(NavigationItem value)
    {
        UseEditorMix();
        if (value.Page != Settings)
            Settings.CanReturnToPlay = false; // the way back to the play view ends elsewhere (#117)
        if (value.Page is SettingsPageViewModel settings)
            settings.Shown();
    }

    /// <summary>Selects the n-th navigation item (1-based), e.g. for Ctrl+1…Ctrl+5.</summary>
    /// <summary>The library's backup reminder (#88): at start, from the first stored run and the last backup.</summary>
    public async Task UpdateBackupReminderAsync()
    {
        if (Settings.Backup is not { } backup)
            return;
        var runs = await LibraryService.RunsAsync();
        Library.BackupReminder = backup.ReminderText(runs.Count == 0 ? null : runs[0].StartedAt);
    }

    /// <summary>About Drumpilot (#172).</summary>
    public AboutPageViewModel About { get; }

    /// <summary>The help's topics (#171).</summary>
    public HelpPageViewModel Help { get; }

    /// <summary>Opens a help topic (the browser; tests replace it).</summary>
    public Action<string> OpenHelp { get; set; } = HelpTopics.Open;

    /// <summary>The help topic of what is shown (#171): F1 opens it.</summary>
    public string CurrentHelpTopic =>
        ShowPlayInWindow ? "play"
        : IsImportOpen ? "library"
        : IsAlignOpen ? "backing"
        : CurrentPage == Library ? "library"
        : CurrentPage == Courses ? "courses"
        : CurrentPage == Editor ? "editor"
        : CurrentPage == Statistics ? "statistics"
        : CurrentPage == Metronome ? "play"
        : CurrentPage == Settings ? Settings.SelectedTab switch
        {
            SettingsTab.Practice => "judging",
            SettingsTab.Library => "library",
            SettingsTab.Appearance => HelpTopics.Index,
            _ => "setup",
        }
        : HelpTopics.Index;

    [RelayCommand]
    public void OpenHelpForCurrentView()
    {
        IsCheatSheetOpen = false;
        OpenHelp(CurrentHelpTopic);
    }

    public void NavigateToSettings() => NavigateTo(Settings);

    /// <summary>Shows a page of the sidebar.</summary>
    public void NavigateTo(PageViewModel page) => Navigate(Items.IndexOf(Items.First(i => i.Page == page)) + 1);

    /// <summary>The free-play metronome (#148).</summary>
    public MetronomePageViewModel Metronome { get; }

    private static async Task CopyToClipboardAsync(string text)
    {
        if ((Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Clipboard is { } clipboard)
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
    }

    public void Navigate(int number)
    {
        if (number < 1 || number > Items.Count)
            return;
        IsImportOpen = false; // navigating leaves the import review (it is discarded)
        if (IsAlignOpen)
            Align.CancelCommand.Execute(null); // and the alignment, unsaved
        // The settings opened from the play view keep a way back to it (#117): playback pauses on its bar.
        var toSettingsFromPlay = ShowPlayInWindow && Items[number - 1].Page == Settings;
        _behindPlay = toSettingsFromPlay ? SelectedItem : null;
        if (toSettingsFromPlay && Play.IsPlaying)
            Play.PlayStopCommand.Execute(null);
        if (ShowPlayInWindow)
            ClosePlay(); // navigating leaves the play view (a popped-out one stays)
        SelectedItem = Items[number - 1];
        Settings.CanReturnToPlay = toSettingsFromPlay;
    }
}

public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsStore _store;
    private readonly Action<AppTheme> _applyTheme;

    public SettingsPageViewModel(SettingsStore store, Action<AppTheme> applyTheme, IAudioOutput audio, Drumpilot.Midi.IMidiInput midi, IDeviceStore mappings) : base(Strings.NavSettings, CommandScope.Settings)
    {
        _store = store;
        _applyTheme = applyTheme;
        _theme = store.Load().Theme;
        _colourBlindFeedback = store.Load().ColourBlindFeedback;
        _assistantEnabled = store.Load().AssistantEnabled;
        Notation = new NotationPreferences(store);
        Audio = new AudioSettingsViewModel(store, audio);
        AudioService = new AudioService(audio, store);
        Playback = new PlaybackSettingsViewModel(store, AudioService);
        MidiService = new MidiService(midi, store, mappings);
        // #75: the kit heard through Drumpilot, on the MIDI thread; the output starts at once if it is switched on.
        MidiService.KitEventReceived += e => AudioService.PlayKit(e);
        // #110: a VST3 instrument gets the module's own MIDI, and the song's drums on the module's notes (its profile).
        MidiService.MessageReceived += AudioService.PlayKitMidi;
        AudioService.KitProfile = MidiService.Profile;
        MidiService.ProfileChanged += () => AudioService.KitProfile = MidiService.Profile;
        _ = AudioService.StartKitAsync();
        // #199: the saved input opens at start (unless the user disconnected it, #120), so the kit is heard and judged at once; before,
        // only the MIDI settings, a run, the editor's kit input or the latency test opened it. Not plugged in: it stays closed quietly.
        _ = MidiService.EnsureOpenAsync();
        Midi = new MidiSettingsViewModel(MidiService, Post);
        KitVoices = new KitVoicesViewModel(store);
        Mapping = new MappingViewModel(MidiService, Post, KitVoices);
        Latency = new LatencyViewModel(AudioService, MidiService, store, Post);
        Difficulty = new DifficultyViewModel(store);
        Tabs =
        [
            new(SettingsTab.Audio, Strings.SettingsTabAudio, null),
            new(SettingsTab.Midi, Strings.SettingsTabMidi, null),
            new(SettingsTab.Latency, Strings.SettingsTabLatency, null),
            new(SettingsTab.Practice, Strings.SettingsTabPractice, null),
            new(SettingsTab.Library, Strings.SettingsTabLibrary, null),
            new(SettingsTab.Appearance, Strings.SettingsTabAppearance, null),
        ];
    }

    /// <summary>The tabs of mockup 08; tabs of later issues are disabled and name their issue.</summary>
    public IReadOnlyList<SettingsTabOption> Tabs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAudioTab), nameof(IsMidiTab), nameof(IsLatencyTab), nameof(IsPracticeTab), nameof(IsLibraryTab), nameof(IsAppearanceTab))]
    private SettingsTab _selectedTab;

    public bool IsAudioTab => SelectedTab == SettingsTab.Audio;
    public bool IsMidiTab => SelectedTab == SettingsTab.Midi;
    public bool IsLatencyTab => SelectedTab == SettingsTab.Latency;
    public bool IsPracticeTab => SelectedTab == SettingsTab.Practice;
    public bool IsLibraryTab => SelectedTab == SettingsTab.Library;
    public bool IsAppearanceTab => SelectedTab == SettingsTab.Appearance;

    [RelayCommand]
    private void SelectTab(SettingsTab tab) => SelectedTab = tab;

    partial void OnSelectedTabChanged(SettingsTab value)
    {
        foreach (var tab in Tabs)
            tab.IsSelected = tab.Tab == value;
        Shown();
    }

    public AudioSettingsViewModel Audio { get; }

    /// <summary>Plays songs through the engine; shared with the editor (#23) and the play view (#22).</summary>
    public AudioService AudioService { get; }

    public PlaybackSettingsViewModel Playback { get; }

    /// <summary>The drum module's input (#24); shared with judging and step input.</summary>
    public MidiService MidiService { get; }

    public MidiSettingsViewModel Midi { get; }

    public MappingViewModel Mapping { get; }

    /// <summary>The optional voices of the kit (#119), shared by the mapping and the editor.</summary>
    public KitVoicesViewModel KitVoices { get; }

    /// <summary>Settings → Library: the watch folders (#121); set by the main window, which owns the library.</summary>
    public WatchFoldersViewModel? WatchFolders { get; set; }

    /// <summary>Backup and restore (#88); set by the main window.</summary>
    public BackupViewModel? Backup { get; set; }

    internal SettingsStore Store => _store;

    /// <summary>Settings → Latency (#28).</summary>
    public LatencyViewModel Latency { get; }

    /// <summary>Settings → Practice: the difficulty of judging (#31), shared with the play view.</summary>
    public DifficultyViewModel Difficulty { get; }

    /// <summary>The settings were opened from the play view (#117): a button and Esc go back to it, with its song and position.</summary>
    [ObservableProperty]
    private bool _canReturnToPlay;

    public Action? ReturnToPlay { get; set; }

    [RelayCommand]
    private void BackToPlay()
    {
        if (CanReturnToPlay)
            ReturnToPlay?.Invoke();
    }

    /// <summary>Esc in the settings: stops the learn wizard (#26), otherwise goes back to the play view if it came from there.</summary>
    public void Escape()
    {
        if (Mapping.IsLearning)
            Mapping.StopLearnCommand.Execute(null);
        else
            BackToPlay();
    }

    private static void Post(Action action) => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    /// <summary>The page or a tab became visible: the Audio tab reads the drivers, the MIDI tab the inputs, the first time.</summary>
    public void Shown()
    {
        if (IsAudioTab && !Audio.IsLoaded)
            _ = Audio.LoadAsync();
        if (IsMidiTab && !Midi.IsLoaded)
            _ = Midi.LoadAsync();
        if (IsLatencyTab && !Latency.IsLoaded)
            _ = Latency.LoadAsync();
    }

    /// <summary>Notation display preferences, shared with every notation view.</summary>
    public NotationPreferences Notation { get; }

    public IReadOnlyList<StickingOption> StickingOptions { get; } =
    [
        new(Drumpilot.Notation.StickingPlacement.Below, Strings.StickingBelow),
        new(Drumpilot.Notation.StickingPlacement.Above, Strings.StickingAbove),
    ];

    public StickingOption SelectedSticking
    {
        get => StickingOptions.First(o => o.Placement == Notation.Sticking);
        set
        {
            Notation.Sticking = value.Placement;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<ThemeOption> Themes { get; } =
    [
        new(AppTheme.System, Strings.ThemeSystem),
        new(AppTheme.Light, Strings.ThemeLight),
        new(AppTheme.Dark, Strings.ThemeDark),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTheme))]
    private AppTheme _theme;

    public ThemeOption SelectedTheme
    {
        get => Themes.First(t => t.Theme == Theme);
        set => Theme = value.Theme;
    }

    partial void OnThemeChanged(AppTheme value)
    {
        _applyTheme(value);
        _store.Save(_store.Load() with { Theme = value });
    }

    /// <summary>#87: the colour-blind safe feedback palette.</summary>
    [ObservableProperty]
    private bool _colourBlindFeedback;

    partial void OnColourBlindFeedbackChanged(bool value)
    {
        FeedbackPalette.Apply(value);
        _store.Save(_store.Load() with { ColourBlindFeedback = value });
    }

    // #195: the MCP server comes with the app (the installer puts it into "mcp" next to it); the player switches it on and copies the
    // snippet for their assistant's configuration.

    /// <summary>An AI assistant may use Drumpilot (#195); the app's bridge and the server's tools check it on every call.</summary>
    [ObservableProperty]
    private bool _assistantEnabled;

    partial void OnAssistantEnabledChanged(bool value) => _store.Save(_store.Load() with { AssistantEnabled = value });

    /// <summary>The MCP server installed with the app (#195).</summary>
    public static string AssistantServerPath { get; } = Path.Combine(AppContext.BaseDirectory, "mcp", "Drumpilot.Mcp.exe");

    /// <summary>The server is missing (a build from source has none; the installed app has it).</summary>
    public static bool AssistantMissing { get; } = !File.Exists(AssistantServerPath);

    /// <summary>The entry for an assistant's MCP configuration (Claude Desktop's <c>claude_desktop_config.json</c>).</summary>
    public static string AssistantSnippet { get; } = AssistantSnippetFor(AssistantServerPath);

    internal static string AssistantSnippetFor(string serverPath) =>
        $$"""
        {
          "mcpServers": {
            "drumpilot": {
              "command": "{{System.Text.Json.JsonEncodedText.Encode(serverPath)}}"
            }
          }
        }
        """;
}

public enum SettingsTab
{
    Audio,
    Midi,
    Latency,
    Practice,
    Library,
    Appearance,
}

/// <summary>One tab of the settings page; <paramref name="comingWith"/> names the issue of a tab that is not there yet.</summary>
public sealed partial class SettingsTabOption(SettingsTab tab, string label, string? comingWith) : ObservableObject
{
    public SettingsTab Tab { get; } = tab;
    public string Label { get; } = label;
    public string? ToolTip { get; } = comingWith;
    public bool IsEnabled { get; } = comingWith is null;

    [ObservableProperty]
    private bool _isSelected = tab == SettingsTab.Audio;
}

public sealed record ThemeOption(AppTheme Theme, string Label);

public sealed record StickingOption(Drumpilot.Notation.StickingPlacement Placement, string Label);
