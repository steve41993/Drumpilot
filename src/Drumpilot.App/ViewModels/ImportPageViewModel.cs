using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Data;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.ViewModels;

/// <summary>A track of the imported file in the review's list.</summary>
public sealed partial class ImportTrackOption(ImportedTrack track, string detail) : ObservableObject
{
    public ImportedTrack Track { get; } = track;
    public string Name => Track.Name;
    public string Detail { get; } = detail;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>A voice a sound can be assigned to, or Ignore (<see cref="Sound"/> null).</summary>
public sealed record SoundChoice(string Label, DrumSound? Sound);

/// <summary>
/// A sound of the file without a voice of its own (#36, #38): either still undecided (<see cref="IsOpen"/>) or assigned by a default,
/// e.g. "Cabasa ×104 → open hi-hat". Choosing a voice or Ignore re-converts the track.
/// </summary>
public sealed partial class SoundRow : ObservableObject
{
    private readonly Action _changed;

    public SoundRow(int key, string name, int notes, SoundChoice? current, string origin, IReadOnlyList<SoundChoice> choices, Action changed)
    {
        Key = key;
        Name = name;
        _notes = notes;
        Choices = choices;
        _changed = changed;
        Show(current, origin);
    }

    public int Key { get; }
    public string Name { get; }
    public IReadOnlyList<SoundChoice> Choices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    private int _notes;

    public string Label => $"{Name} ×{Notes}";

    /// <summary>The voice (or Ignore); null while undecided.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private SoundChoice? _choice;

    /// <summary>The player has chosen (the choice is passed to the conversion); a default only shows its proposal.</summary>
    public bool IsChosen { get; private set; }

    public bool IsOpen => Choice is null;

    /// <summary>Where a proposal comes from: "default", "remembered" (#122), or empty for the player's choice / undecided.</summary>
    [ObservableProperty]
    private string _origin = "";

    private bool _showing;

    partial void OnChoiceChanged(SoundChoice? value)
    {
        if (_showing)
            return;
        IsChosen = true;
        Origin = "";
        _changed();
    }

    /// <summary>Shows a default's proposal without counting it as the player's choice.</summary>
    internal void Show(SoundChoice? value, string origin)
    {
        _showing = true;
        Choice = value;
        Origin = value is null ? "" : origin;
        _showing = false;
    }
}

/// <summary>A section chip; a click shows it in the preview.</summary>
public sealed partial class SectionChip(string name, int first, int last) : ObservableObject
{
    public string Name { get; } = name;
    public int First { get; } = first;
    public int Last { get; } = last;
    public string Label => $"{Name} · {First}–{Last}";

    [ObservableProperty]
    private bool _isSelected;
}

public sealed record GridOption(QuantizeGrid Grid, string Label);

/// <summary>A bar with notes that may not be playable (#127): its number in the file, and what is wrong where (the tooltip).</summary>
public sealed record ClusterBar(int Bar, string Label, string Details);

/// <summary>The library item a changed watch-folder file was imported as (#121), and its bar count.</summary>
public sealed record UpdateTarget(LibraryEntry Item, int Bars);

/// <summary>
/// The import review (#38, mockup 07): pick the drum track, check title, artist, type and tags, assign sounds without a voice
/// (or ignore them), choose where the song starts, preview a section with playback, then add it to the library, practise it
/// once without saving, or discard it. MIDI files also choose their quantization grid (#35).
/// </summary>
public sealed partial class ImportPageViewModel : PageViewModel
{
    public const int PreviewBars = 8;

    private static readonly CompositeFormat HeadingFormat = CompositeFormat.Parse(Strings.ImportHeading);
    private static readonly CompositeFormat SummaryFormat = CompositeFormat.Parse(Strings.ImportSummary);
    private static readonly CompositeFormat OpenSoundsFormat = CompositeFormat.Parse(Strings.ImportOpenSounds);
    private static readonly CompositeFormat ClustersFormat = CompositeFormat.Parse(Strings.ImportClustersText);
    private static readonly CompositeFormat ClustersMoreFormat = CompositeFormat.Parse(Strings.ImportClustersMore);
    private static readonly CompositeFormat ClusterBarFormat = CompositeFormat.Parse(Strings.ImportClusterBar);
    private static readonly CompositeFormat ClusterPositionFormat = CompositeFormat.Parse(Strings.ImportClusterPosition);
    private static readonly CompositeFormat PreviewFormat = CompositeFormat.Parse(Strings.ImportPreviewTitle);
    private static readonly CompositeFormat ExistingFormat = CompositeFormat.Parse(Strings.ImportAlreadyInLibrary);
    private static readonly CompositeFormat StartFormat = CompositeFormat.Parse(Strings.ImportStartHint);
    private static readonly CompositeFormat TempoFormat = CompositeFormat.Parse(Strings.ImportTempoFromFile);
    private static readonly CompositeFormat OtherTrackFormat = CompositeFormat.Parse(Strings.ImportTrackOther);
    private static readonly CompositeFormat ChangedFormat = CompositeFormat.Parse(Strings.ImportChangedFile);
    private static readonly CompositeFormat BarsChangedFormat = CompositeFormat.Parse(Strings.ImportBarsChanged);
    private static readonly CompositeFormat SheetMisreadFormat = CompositeFormat.Parse(Strings.ImportSheetMisread);

    private readonly ImportService _import;
    private readonly AudioService? _audio;
    private readonly Action _close;
    private readonly Action<Song, string, LibraryItemType> _practise;
    private readonly Func<int, Task> _added;
    private readonly Dictionary<int, SoundRow> _soundRows = [];
    private ImportedFile? _file;
    private Dictionary<int, DrumSound?> _remembered = [];
    private Song? _converted;
    private bool _loading;

    public ImportPageViewModel(CommandRegistry commands, ImportService import, AudioService? audio, Action close,
        Action<Song, string, LibraryItemType> practise, Func<int, Task> added)
        : base(Strings.ImportTitle, CommandScope.Import)
    {
        _import = import;
        _audio = audio;
        _close = close;
        _practise = practise;
        _added = added;
        if (audio is not null)
            audio.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AudioService.IsPlaying))
                    OnPropertyChanged(nameof(IsPlaying));
            };
        string Import(string id, string title, string gesture, Action action) =>
            commands.Register($"import.{id}", title, gesture, CommandScope.Import, action).TitleWithGesture;
        DiscardTip = Import("discard", Strings.CommandImportDiscard, "Escape", () => DiscardCommand.Execute(null));
        AddTip = Import("add", Strings.CommandImportAdd, "Ctrl+S", () => (IsUpdate ? UpdateItemCommand : AddCommand).Execute(null));
        PractiseTip = Import("practise", Strings.CommandImportPractise, "Ctrl+P", () => PractiseCommand.Execute(null));
        PlayTip = Import("preview", Strings.CommandImportPreview, "Space", () => PlayPreviewCommand.Execute(null));
        VoiceChoices =
        [
            .. Voices.Select(v => new SoundChoice(v.Label, v.Sound)),
            new(Strings.ImportIgnore, null),
        ];
    }

    public string DiscardTip { get; }
    public string AddTip { get; }
    public string PractiseTip { get; }
    public string PlayTip { get; }

    private static readonly (string Label, DrumSound Sound)[] Voices =
    [
        (Strings.InstrumentKick, new(DrumInstrument.Kick)),
        (Strings.InstrumentKick2, new(DrumInstrument.Kick2)),
        (Strings.InstrumentSnare, new(DrumInstrument.Snare)),
        (Strings.ImportVoiceRimshot, new(DrumInstrument.Snare, Zone.Rim)),
        (Strings.ImportVoiceCrossStick, new(DrumInstrument.Snare, Zone.CrossStick)),
        (Strings.InstrumentHiHat, new(DrumInstrument.HiHat)),
        (Strings.ImportVoiceOpenHiHat, new(DrumInstrument.HiHat, Articulation: Articulation.Open)),
        (Strings.InstrumentHiHatPedal, new(DrumInstrument.HiHatPedal)),
        (Strings.InstrumentTom1, new(DrumInstrument.Tom1)),
        (Strings.InstrumentTom2, new(DrumInstrument.Tom2)),
        (Strings.InstrumentTom3, new(DrumInstrument.Tom3)),
        (Strings.InstrumentTom4, new(DrumInstrument.Tom4)),
        (Strings.InstrumentFloorTom, new(DrumInstrument.FloorTom)),
        (Strings.InstrumentCrash1, new(DrumInstrument.Crash1)),
        (Strings.InstrumentCrash2, new(DrumInstrument.Crash2)),
        (Strings.InstrumentChina, new(DrumInstrument.China)),
        (Strings.InstrumentSplash, new(DrumInstrument.Splash)),
        (Strings.InstrumentRide, new(DrumInstrument.Ride)),
        (Strings.ImportVoiceRideBell, new(DrumInstrument.Ride, Zone.Bell)),
        (Strings.InstrumentCowbell, new(DrumInstrument.Cowbell)),
        (Strings.InstrumentTambourine, new(DrumInstrument.Tambourine)),
        (Strings.InstrumentClap, new(DrumInstrument.Clap)),
    ];

    /// <summary>The choices of a sound row: the voices, and Ignore (undecided shows the combo box's placeholder).</summary>
    public IReadOnlyList<SoundChoice> VoiceChoices { get; }

    [ObservableProperty]
    private string _heading = "";

    [ObservableProperty]
    private string _summary = "";

    /// <summary>"Already in your library as …" (same file by hash), or empty.</summary>
    [ObservableProperty]
    private string _existingText = "";

    /// <summary>A PDF sheet (#73) was read from its notation: a reminder to check the bars, and how many did not add up.</summary>
    [ObservableProperty]
    private string _sheetText = "";

    private int? _existingItem;

    public ObservableCollection<ImportTrackOption> Tracks { get; } = [];

    /// <summary>The file has no percussion track: the player may still try one.</summary>
    [ObservableProperty]
    private bool _hasNoDrumTrack;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(UpdateItemCommand), nameof(PractiseCommand), nameof(PlayPreviewCommand))]
    private ImportTrackOption? _selectedTrack;

    [ObservableProperty]
    private string _songTitle = "";

    [ObservableProperty]
    private string _artist = "";

    [ObservableProperty]
    private LibraryItemType _type = LibraryItemType.Song;

    public bool IsTechnique => Type == LibraryItemType.Technique;

    partial void OnTypeChanged(LibraryItemType value) => OnPropertyChanged(nameof(IsTechnique));

    [RelayCommand]
    private void SetType(LibraryItemType type) => Type = type;

    /// <summary>Tags, comma separated.</summary>
    [ObservableProperty]
    private string _tags = "";

    [ObservableProperty]
    private string _tempoText = "";

    /// <summary>1-based bar the song starts at; bars before it are left out (long empty intros, #33).</summary>
    [ObservableProperty]
    private decimal _startBar = 1;

    [ObservableProperty]
    private string _startHint = "";

    [ObservableProperty]
    private int _barCount = 1;

    public bool CanQuantize => _file?.CanQuantize == true;

    public IReadOnlyList<GridOption> Grids { get; } =
    [
        new(QuantizeGrid.Auto, Strings.ImportGridAuto),
        new(QuantizeGrid.ThirtySecond, "1/32"),
        new(QuantizeGrid.Sixteenth, "1/16"),
        new(QuantizeGrid.Eighth, "1/8"),
        new(QuantizeGrid.SixteenthTriplet, Strings.ImportGridSixteenthTriplet),
        new(QuantizeGrid.EighthTriplet, Strings.ImportGridEighthTriplet),
    ];

    [ObservableProperty]
    private GridOption? _selectedGrid;

    public ObservableCollection<SectionChip> Sections { get; } = [];

    public ObservableCollection<SoundRow> Sounds { get; } = [];

    /// <summary>Bars with notes a drummer cannot (or can hardly) play together (#127), from the start bar on; at most <see cref="MaxClusterBars"/>.</summary>
    public ObservableCollection<ClusterBar> ClusterBars { get; } = [];

    public const int MaxClusterBars = 8;

    /// <summary>"27 position(s) in 12 bar(s) need more than four limbs …", empty when every position can be played.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClusters))]
    private string _clustersText = "";

    public bool HasClusters => ClustersText.Length > 0;

    /// <summary>"+3 more" when there are more bars than chips.</summary>
    [ObservableProperty]
    private string _clustersMoreText = "";

    /// <summary>The measures of the preview (its own indices) with such notes: marked in the notation.</summary>
    [ObservableProperty]
    private IReadOnlyList<int>? _previewWarnings;

    private IReadOnlyList<UnplayableCluster> _clusters = [];

    /// <summary>Sounds still without a voice: the song cannot be added before they are decided.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenSounds))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand), nameof(UpdateItemCommand), nameof(PractiseCommand))]
    private int _openSounds;

    public bool HasOpenSounds => OpenSounds > 0;

    [ObservableProperty]
    private string _openSoundsText = "";

    public bool HasSounds => Sounds.Count > 0;

    /// <summary>The bars shown in the preview (a section, or the first bars from the start).</summary>
    [ObservableProperty]
    private Song? _preview;

    [ObservableProperty]
    private string _previewTitle = "";

    public bool IsPlaying => _audio?.IsPlaying == true;

    /// <summary>The song as it will be stored: the converted track from the start bar, with the edited metadata.</summary>
    public Song? Result => Edited is { } edited ? WithMetadata(ImportService.Trim(edited, (int)StartBar - 1)) : null;

    /// <summary>Shows a freshly opened file.</summary>
    /// <param name="update">A changed file of a watch folder (#121): the item it was imported as, which "Update item" replaces.</param>
    public void Load(ImportResult result, UpdateTarget? update = null)
    {
        var file = result.File ?? throw new ArgumentException("No file.", nameof(result));
        _loading = true;
        try
        {
            _audio?.Stop();
            _file = file;
            _soundRows.Clear();
            Sounds.Clear();
            Suggestions.Clear(); // #128: suggestions belong to the file they were made for
            SuggestionsText = "";
            OnPropertyChanged(nameof(HasSuggestions));
            Heading = string.Format(CultureInfo.CurrentCulture, HeadingFormat, file.FileName);
            Summary = string.Format(CultureInfo.CurrentCulture, SummaryFormat, file.Format, file.Tracks.Count, file.Bars,
                file.Duration.ToString(@"m\:ss", CultureInfo.CurrentCulture));
            _existingItem = result.ExistingItem;
            _remembered = result.Remembered?.ToDictionary() ?? [];
            OnPropertyChanged(nameof(HasRemembered));
            ExistingText = result.ExistingItem is null ? "" : string.Format(CultureInfo.CurrentCulture, ExistingFormat, file.Title);
            SheetText = file.FormatKey != "pdf" ? ""
                : file.MisreadBars == 0 ? Strings.ImportSheetCheck
                : string.Format(CultureInfo.CurrentCulture, SheetMisreadFormat, file.MisreadBars);
            Tracks.Clear();
            foreach (var t in file.Tracks)
                Tracks.Add(new ImportTrackOption(t, TrackDetail(t, t.Index == file.DrumTrack)));
            HasNoDrumTrack = file.DrumTrack is null;
            SongTitle = file.Title;
            Artist = file.Artist ?? "";
            Type = LibraryItemType.Song;
            Tags = "";
            _update = update;
            if (update is { Item: var item })
            {
                // The review shows what the item will be: its own title, type and tags, which the player may edit.
                (SongTitle, Artist, Type, Tags) = (item.Title, item.Artist ?? "", item.Type, string.Join(", ", item.Tags));
            }
            UpdateText = update is null ? "" : string.Format(CultureInfo.CurrentCulture, ChangedFormat, update.Item.Title);
            OnPropertyChanged(nameof(IsUpdate));
            TempoText = string.Format(CultureInfo.CurrentCulture, TempoFormat, Math.Round(file.TempoBpm));
            BarCount = file.Bars;
            SelectedGrid = Grids[0];
            OnPropertyChanged(nameof(CanQuantize));
            Sections.Clear();
            foreach (var s in file.Sections)
                Sections.Add(new SectionChip(s.Name, s.FirstBar, s.LastBar));
            SelectedTrack = Tracks.FirstOrDefault(t => t.Track.Index == file.DrumTrack) ?? (HasNoDrumTrack ? null : Tracks.FirstOrDefault());
        }
        finally
        {
            _loading = false;
        }
        Convert(proposeStart: true);
    }

    private static string TrackDetail(ImportedTrack t, bool proposed) =>
        t.IsPercussion
            ? proposed ? Strings.ImportTrackDrumsDetected : Strings.ImportTrackPercussion
            : string.Format(CultureInfo.CurrentCulture, OtherTrackFormat, t.Notes);

    [RelayCommand]
    private void SelectTrack(ImportTrackOption track) => SelectedTrack = track;

    partial void OnSelectedTrackChanged(ImportTrackOption? value)
    {
        foreach (var t in Tracks)
            t.IsSelected = t == value;
        if (!_loading)
        {
            _soundRows.Clear();
            Sounds.Clear();
            Convert(proposeStart: true);
        }
    }

    partial void OnSelectedGridChanged(GridOption? value)
    {
        if (!_loading)
            Convert(proposeStart: false);
    }

    partial void OnStartBarChanged(decimal value)
    {
        OnPropertyChanged(nameof(BarsChangedText));
        if (!_loading)
        {
            UpdateClusters();
            ShowPreview(Sections.FirstOrDefault(s => s.IsSelected));
        }
    }

    // The bars from the start bar on with notes that may not be playable (#127): the summary, a chip per bar, and the preview marks.
    private void UpdateClusters()
    {
        var start = (int)StartBar - 1;
        var bars = _clusters.Where(c => c.MeasureIndex >= start).GroupBy(c => c.MeasureIndex).ToList();
        ClusterBars.Clear();
        var culture = CultureInfo.CurrentCulture;
        foreach (var bar in bars.Take(MaxClusterBars))
        {
            var signature = _converted!.Measures[bar.Key].TimeSignature;
            var details = string.Join("\n", bar.Select(c => string.Format(culture, ClusterPositionFormat,
                (1 + (double)c.Offset / signature.TicksPerBeat).ToString("0.##", culture),
                string.Join(" + ", c.Instruments.Select(NoteText.Instrument)),
                c.Problem == ClusterProblem.TooManyLimbs ? Strings.ImportClusterTooManyLimbs : Strings.ImportClusterStackedCymbals)));
            ClusterBars.Add(new ClusterBar(bar.Key + 1, string.Format(culture, ClusterBarFormat, bar.Key + 1), details));
        }
        ClustersMoreText = bars.Count > MaxClusterBars ? string.Format(culture, ClustersMoreFormat, bars.Count - MaxClusterBars) : "";
        ClustersText = bars.Count == 0 ? "" : string.Format(culture, ClustersFormat, bars.Sum(b => b.Count()), bars.Count);
    }

    /// <summary>Shows a bar with notes that may not be playable in the preview (#127), from that bar on.</summary>
    [RelayCommand]
    private void ShowClusterBar(ClusterBar bar)
    {
        foreach (var s in Sections)
            s.IsSelected = false;
        ShowPreview(bar.Bar - 1, PreviewBars, string.Format(CultureInfo.CurrentCulture, ClusterBarFormat, bar.Bar));
    }

    // Converts the chosen track with the player's choices; the sound rows keep their choices across conversions.
    private void Convert(bool proposeStart)
    {
        if (_file is null || SelectedTrack is null)
        {
            _converted = null;
            _clusters = [];
            UpdateClusters();
            Preview = null;
            OpenSounds = 0;
            OpenSoundsText = "";
            return;
        }
        // Remembered choices (#122) apply like the player's own; this review's choices win.
        var choices = new Dictionary<int, DrumSound?>(_remembered);
        foreach (var (key, sound) in Chosen())
            choices[key] = sound;
        var result = _file.ToSong(SelectedTrack.Track.Index, choices, SelectedGrid?.Grid ?? QuantizeGrid.Auto);
        _converted = result.Song;
        _clusters = Playability.Check(Edited!); // with the accepted cleanups (#128)
        foreach (var u in result.Unmapped)
            Row(u.Key, u.Name, u.Notes, null, "");
        foreach (var a in result.Assigned)
            Row(a.Key, a.Name, a.Notes, a.Sound is { } s ? VoiceChoices.FirstOrDefault(c => c.Sound == s) ?? new SoundChoice(s.Instrument.ToString(), s) : VoiceChoices[^1],
                _remembered.ContainsKey(a.Key) ? Strings.ImportOriginRemembered : Strings.ImportOriginDefault);
        OpenSounds = Sounds.Count(r => r.IsOpen);
        OpenSoundsText = OpenSounds == 0 ? "" : string.Format(CultureInfo.CurrentCulture, OpenSoundsFormat, OpenSounds);
        OnPropertyChanged(nameof(HasSounds));
        if (proposeStart)
        {
            // Long empty intros: start at the first bar with drums (the player can change it).
            var first = result.Song.Measures.ToList().FindIndex(m => m.Notes.Count > 0);
            _loading = true;
            StartBar = first > 0 ? first + 1 : 1;
            _loading = false;
            StartHint = first > 0 ? string.Format(CultureInfo.CurrentCulture, StartFormat, first) : "";
        }
        UpdateClusters();
        ShowPreview(Sections.FirstOrDefault(s => s.IsSelected));
        AddCommand.NotifyCanExecuteChanged();
        UpdateItemCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(BarsChangedText));
        PractiseCommand.NotifyCanExecuteChanged();
    }

    private void Row(int key, string name, int notes, SoundChoice? proposal, string origin)
    {
        if (_soundRows.TryGetValue(key, out var row))
        {
            row.Notes = notes;
            if (!row.IsChosen)
                row.Show(proposal, origin);
            return;
        }
        row = new SoundRow(key, name, notes, proposal, origin, VoiceChoices, () =>
        {
            if (!_loading)
                Convert(proposeStart: false);
        });
        _soundRows[key] = row;
        Sounds.Add(row);
    }

    [RelayCommand]
    private void SelectSection(SectionChip section)
    {
        var selected = !section.IsSelected;
        foreach (var s in Sections)
            s.IsSelected = false;
        section.IsSelected = selected;
        ShowPreview(selected ? section : null);
    }

    // The preview: a selected section, or the first bars from the start bar.
    private void ShowPreview(SectionChip? section)
    {
        var first = section is null ? (int)StartBar - 1 : section.First - 1;
        var count = section is null ? PreviewBars : section.Last - section.First + 1;
        ShowPreview(first, count, section?.Name ?? Strings.ImportPreviewStart);
    }

    // The preview of count bars from the bar at index first, with the bars that may not be playable marked (#127).
    private void ShowPreview(int first, int count, string name)
    {
        if (Edited is not { } edited)
            return;
        first = Math.Clamp(first, 0, Math.Max(0, edited.Measures.Count - 1));
        count = Math.Min(count, PreviewBars * 2);
        (_previewFirst, _previewCount, _previewName) = (first, count, name);
        Preview = ImportService.Trim(edited, first, count);
        SuggestionHeads = HeadsIn(Preview, first); // #128
        PreviewWarnings = _clusters.Select(c => c.MeasureIndex - first).Where(i => i >= 0 && i < count).Distinct().ToList();
        PreviewTitle = string.Format(CultureInfo.CurrentCulture, PreviewFormat, name, first + 1, Math.Min(first + count, edited.Measures.Count));
    }

    private int _previewFirst;
    private int _previewCount = PreviewBars;
    private string _previewName = "";

    private Song WithMetadata(Song song) => song with
    {
        Metadata = new SongMetadata(string.IsNullOrWhiteSpace(SongTitle) ? _file!.Title : SongTitle.Trim(), string.IsNullOrWhiteSpace(Artist) ? null : Artist.Trim())
        {
            Tags = Tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
        },
    };

    private bool CanUse() => _converted is not null && OpenSounds == 0;

    private UpdateTarget? _update;

    /// <summary>The file changed since it was imported (#121): "Update item" is the main action, "Add as new item" the other.</summary>
    public bool IsUpdate => _update is not null;

    [ObservableProperty]
    private string _updateText = "";

    /// <summary>Warns when the updated song has another bar count than the item (progress per bar may no longer match).</summary>
    public string BarsChangedText => _update is { Bars: > 0 } u && Result is { } song && song.Measures.Count != u.Bars
        ? string.Format(CultureInfo.CurrentCulture, BarsChangedFormat, u.Bars, song.Measures.Count)
        : "";

    public string UpdateTip { get; } = Strings.CommandImportUpdate + " (Ctrl+S)";

    private bool CanUpdate() => IsUpdate && CanUse();

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateItemAsync()
    {
        if (Result is not { } song || _file is null || _update is not { } update)
            return;
        _audio?.Stop();
        await RememberAsync();
        await _import.ReplaceAsync(update.Item.Id, _file, song, Type);
        AddedItem = update.Item.Id;
        _close();
        await _added(update.Item.Id);
    }

    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task AddAsync()
    {
        if (Result is not { } song || _file is null)
            return;
        _audio?.Stop();
        await RememberAsync();
        var id = await _import.AddAsync(_file, song, Type);
        AddedItem = id;
        _close();
        await _added(id);
    }

    [RelayCommand(CanExecute = nameof(CanUse))]
    private async Task PractiseAsync()
    {
        if (Result is not { } song)
            return;
        _audio?.Stop();
        await RememberAsync();
        _practise(song, song.Metadata.Title, Type);
    }

    // The voices the player chose in this review (not the proposals of defaults or remembered choices).
    private Dictionary<int, DrumSound?> Chosen() => _soundRows.Values.Where(r => r.IsChosen).ToDictionary(r => r.Key, r => r.Choice?.Sound);

    // Using the song (add or practise) remembers the choices for the next imports (#122); discarding does not.
    private async Task RememberAsync()
    {
        var chosen = Chosen();
        if (chosen.Count == 0)
            return;
        foreach (var (key, sound) in chosen)
            _remembered[key] = sound;
        await _import.RememberAsync(chosen);
    }

    /// <summary>Choices of earlier reviews are stored (#122): the panel offers to forget them.</summary>
    public bool HasRemembered => _remembered.Count > 0;

    /// <summary>Forgets all remembered choices; the rows go back to the defaults or undecided.</summary>
    [RelayCommand]
    private async Task ForgetChoicesAsync()
    {
        await _import.ForgetAsync();
        _remembered.Clear();
        OnPropertyChanged(nameof(HasRemembered));
        Convert(proposeStart: false);
    }

    private bool CanPreview() => Preview is not null && _audio is not null;

    /// <summary>Plays the previewed bars (drums and metronome), or stops.</summary>
    [RelayCommand(CanExecute = nameof(CanPreview))]
    private void PlayPreview()
    {
        if (_audio is null || Preview is not { } preview)
            return;
        if (_audio.IsPlaying || _audio.IsPreparing)
        {
            _audio.Stop();
            return;
        }
        _ = _audio.PlayAsync(preview);
    }

    partial void OnPreviewChanged(Song? value) => PlayPreviewCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void Discard()
    {
        _audio?.Stop();
        _file = null;
        _close();
    }

    /// <summary>The item the same file was imported as before, to open it instead.</summary>
    public int? ExistingItem => _existingItem;

    /// <summary>The library item the last review was added as.</summary>
    public int? AddedItem { get; private set; }

    /// <summary>The file in review, or null after it was added or discarded.</summary>
    public ImportedFile? File => _file;
}
