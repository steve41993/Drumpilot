using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.App.ViewModels;

/// <summary>A combo box entry: its label (the views bind this non-generic base).</summary>
public record Choice(string Label);

public sealed record Choice<T>(T Value, string Label) : Choice(Label);

/// <summary>
/// The "Metronome &amp; playback" card next to the audio output (#20, #21): click sounds, subdivision, count-in, spoken count-in,
/// custom WAV files and volume, plus a preview that plays a sample groove with count-in. The play view gets the quick toggles
/// of mockup 01 (#22).
/// </summary>
public sealed partial class PlaybackSettingsViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private bool _loading;

    public PlaybackSettingsViewModel(SettingsStore store, AudioService audio)
    {
        _store = store;
        Audio = audio;
        Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AudioService.IsPlaying))
            {
                OnPropertyChanged(nameof(PreviewLabel));
                OnPropertyChanged(nameof(PreviewIcon));
            }
        };
        _loading = true;
        var m = store.Load().Metronome;
        SelectedSound = Sounds.First(s => s.Value == m.Sound);
        SelectedAccentSound = Sounds.First(s => s.Value == m.AccentSound);
        SelectedSubdivision = Subdivisions.First(s => s.Value == m.Subdivision);
        SelectedCountIn = CountIns.First(s => s.Value == Math.Clamp(m.CountInBars, 0, 2));
        MetronomeEnabled = m.Enabled;
        SpokenCountIn = m.SpokenCountIn;
        CountInEveryLoop = m.CountInEveryLoop;
        MetronomeVolume = Math.Round(m.Volume * 100);
        CustomSoundPath = m.CustomSoundPath;
        CustomAccentPath = m.CustomAccentPath;
        var d = store.Load().DrumPlayback;
        DrumsEnabled = d.Enabled;
        DrumsVolume = Math.Round(d.Volume * 100);
        SoundFontPath = d.SoundFontPath;
        BandEnabled = d.BandEnabled;
        BandVolume = Math.Round(d.BandVolume * 100);
        BackingEnabled = d.BackingEnabled;
        BackingVolume = Math.Round(d.BackingVolume * 100);
        KitEnabled = d.KitEnabled;
        KitVolume = Math.Round(d.KitVolume * 100);
        KitPath = d.KitPath;
        KitOwnSounds = d.KitOwnSounds;
        KitSoundsPath = d.KitSoundsPath;
        KitOwnInstance = d.KitOwnInstance;
        var t = store.Load().TempoTrainer;
        t = t.Upgraded();
        (TrainerStepBpm, TrainerCleanLoops, TrainerSlowDownBpm, TrainerBurstPercent, TrainerCleanPerfectPercent) = (t.StepBpm, t.CleanLoops, t.SlowDownBpm, t.BurstPercent, t.CleanPerfectPercent);
        TrainerFailedLoops = t.FailedLoops;
        Scoring = store.Load().Scoring;
        var r = store.Load().DrumRemoval;
        (DrumRemovalModelPath, DrumRemovalHighQuality) = (r.ModelPath, r.HighQuality);
        AutoAlignToleranceMs = store.Load().AutoAlignToleranceMs;
        var g = store.Load().GapClick;
        (GapMode, GapBarsOn, GapBarsOff, GapRandomPercent, GapBeats) = (g.Mode, g.BarsOn, g.BarsOff, g.RandomPercent, g.Beats);
        _loading = false;
    }

    public AudioService Audio { get; }

    public IReadOnlyList<Choice<ClickSound>> Sounds { get; } =
    [
        new(ClickSound.Click, Strings.SoundClick),
        new(ClickSound.ClickHigh, Strings.SoundClickHigh),
        new(ClickSound.Woodblock, Strings.SoundWoodblock),
        new(ClickSound.WoodblockHigh, Strings.SoundWoodblockHigh),
        new(ClickSound.Cowbell, Strings.SoundCowbell),
        new(ClickSound.HiHat, Strings.SoundHiHat),
        new(ClickSound.Custom, Strings.SoundCustom),
    ];

    public IReadOnlyList<Choice<Subdivision>> Subdivisions { get; } =
    [
        new(Subdivision.None, Strings.SubdivisionNone),
        new(Subdivision.Eighths, Strings.SubdivisionEighths),
        new(Subdivision.Triplets, Strings.SubdivisionTriplets),
        new(Subdivision.Sixteenths, Strings.SubdivisionSixteenths),
    ];

    public IReadOnlyList<Choice<int>> CountIns { get; } =
    [
        new(0, Strings.CountInNone),
        new(1, Strings.CountInOneBar),
        new(2, Strings.CountInTwoBars),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomSound))]
    private Choice<ClickSound> _selectedSound = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomAccent))]
    private Choice<ClickSound> _selectedAccentSound = null!;

    [ObservableProperty]
    private Choice<Subdivision> _selectedSubdivision = null!;

    [ObservableProperty]
    private Choice<int> _selectedCountIn = null!;

    [ObservableProperty]
    private bool _metronomeEnabled;

    [ObservableProperty]
    private bool _spokenCountIn;

    /// <summary>A loop (#41) counts in before every round; otherwise it repeats seamlessly (count-in only before the first).</summary>
    [ObservableProperty]
    private bool _countInEveryLoop;

    /// <summary>0–100 %.</summary>
    [ObservableProperty]
    private double _metronomeVolume;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomSoundName))]
    private string? _customSoundPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomAccentName))]
    private string? _customAccentPath;

    /// <summary>Play the notated drums with the SoundFont (#21).</summary>
    [ObservableProperty]
    private bool _drumsEnabled;

    /// <summary>0–100 %.</summary>
    [ObservableProperty]
    private double _drumsVolume;

    /// <summary>The backing track of a song (#63).</summary>
    [ObservableProperty]
    private bool _backingEnabled;

    /// <summary>0–100 %.</summary>
    [ObservableProperty]
    private double _backingVolume;

    /// <summary>The sample kit (#86, .sfz) for the drum playback and the kit: null = the built-in kit,
    /// <see cref="DrumPlaybackSettings.SoundFontSounds"/> = the SoundFont's sounds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KitName), nameof(KitTip), nameof(IsBuiltInKit), nameof(IsSoundFontKit), nameof(IsVstKit), nameof(KitHintText))]
    [NotifyPropertyChangedFor(nameof(KitSoundsName), nameof(IsKitVst), nameof(IsSamePlugin))]
    private string? _kitPath;

    // #200: the kit's hits have their own sounds, or the song's drums'; with the same plug-in, one instance or two.

    /// <summary>The kit's hits have sounds of their own (#200); off = the song's drums' sounds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KitSoundsName), nameof(KitSoundsTip), nameof(IsKitVst), nameof(IsSamePlugin))]
    private bool _kitOwnSounds;

    /// <summary>The kit's own sounds (#200), chosen like <see cref="KitPath"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KitSoundsName), nameof(KitSoundsTip), nameof(IsKitVst), nameof(IsSamePlugin))]
    private string? _kitSoundsPath;

    /// <summary>The same plug-in for both gets a second instance for the kit (#200): independent volumes, twice the memory.</summary>
    [ObservableProperty]
    private bool _kitOwnInstance;

    public string KitSoundsName => !KitOwnSounds ? Strings.KitSoundsSame : SoundsName(KitSoundsPath);

    public string? KitSoundsTip => !KitOwnSounds ? null : KitSoundsPath switch
    {
        null => Strings.KitBuiltInTip,
        DrumPlaybackSettings.SoundFontSounds => null,
        _ => KitSoundsPath,
    };

    /// <summary>The kit's hits play on a VST3 instrument (#200).</summary>
    public bool IsKitVst => VstPlugin.IsPlugin(DrumPlayback.KitChoice());

    /// <summary>The song's drums and the kit use the same plug-in (#200): one instance or two is the player's choice.</summary>
    public bool IsSamePlugin => DrumPlayback.SamePlugin();

    /// <summary>The VST3 instruments installed, for the kit's own sounds (#200).</summary>
    public IReadOnlyList<VstOption> KitVstPlugins => _kitVstPlugins ??= [.. VstPlugin.Installed().Select(p =>
        new VstOption(Path.GetFileNameWithoutExtension(p), p, new RelayCommand(() => UseKitSounds(p))))];

    private IReadOnlyList<VstOption>? _kitVstPlugins;

    /// <summary>The kit's own sounds (#200): a sample kit, a plug-in, null = the built-in kit, "" = the SoundFont's sounds.</summary>
    public void UseKitSounds(string? path)
    {
        KitSoundsPath = path;
        KitOwnSounds = true;
    }

    [RelayCommand]
    private void UseSameKitSounds() => KitOwnSounds = false;

    [RelayCommand]
    private void UseBuiltInKitSounds() => UseKitSounds(null);

    [RelayCommand]
    private void UseSoundFontKitSounds() => UseKitSounds(DrumPlaybackSettings.SoundFontSounds);

    [RelayCommand]
    private Task<bool> OpenKitVstEditorAsync() => Audio.ShowVstEditorAsync(kit: true);

    private static string SoundsName(string? path) => path switch
    {
        null => Strings.KitBuiltIn,
        DrumPlaybackSettings.SoundFontSounds => Strings.KitSoundFontSounds,
        _ => Path.GetFileNameWithoutExtension(path),
    };

    /// <summary>A VST3 instrument plays the drum sounds (#110).</summary>
    public bool IsVstKit => VstPlugin.IsPlugin(KitPath);

    public string KitHintText => IsVstKit ? Strings.KitHintVst : Strings.KitHint;

    /// <summary>The VST3 instruments installed (#110), to choose from.</summary>
    public IReadOnlyList<VstOption> VstPlugins => _vstPlugins ??= [.. VstPlugin.Installed().Select(p =>
        new VstOption(Path.GetFileNameWithoutExtension(p), p, new RelayCommand(() => KitPath = p)))];

    private IReadOnlyList<VstOption>? _vstPlugins;

    public bool HasVstPlugins => VstPlugins.Count > 0;

    [RelayCommand]
    private Task<bool> OpenVstEditorAsync() => Audio.ShowVstEditorAsync();

    public string KitName => SoundsName(KitPath);

    public string? KitTip => KitPath switch
    {
        null => Strings.KitBuiltInTip,
        DrumPlaybackSettings.SoundFontSounds => null,
        _ => KitPath,
    };

    public bool IsBuiltInKit => KitPath is null;

    public bool IsSoundFontKit => KitPath == DrumPlaybackSettings.SoundFontSounds;

    [RelayCommand]
    private void UseBuiltInKit() => KitPath = null;

    [RelayCommand]
    private void UseSoundFontSounds() => KitPath = DrumPlaybackSettings.SoundFontSounds;

    /// <summary>Hear the kit through Drumpilot (#75): switching it on starts the audio output.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSamePlugin))]
    private bool _kitEnabled;

    /// <summary>0–100 %.</summary>
    [ObservableProperty]
    private double _kitVolume;

    /// <summary>The other instruments of an imported song (#62).</summary>
    [ObservableProperty]
    private bool _bandEnabled;

    /// <summary>0–100 %.</summary>
    [ObservableProperty]
    private double _bandVolume;

    /// <summary>An own SoundFont; null = the bundled one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoundFontName))]
    private string? _soundFontPath;

    public string SoundFontName => SoundFontPath is null ? Strings.SoundFontDefault : Path.GetFileName(SoundFontPath);

    [RelayCommand]
    private void UseDefaultSoundFont() => SoundFontPath = null;

    /// <summary>The HTDemucs file the user downloaded for drum removal (#157, ADR-0008); null = the bundled Spleeter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DrumRemovalModelName), nameof(HasDrumRemovalModel))]
    private string? _drumRemovalModelPath;

    /// <summary>HTDemucs at high quality: 50 % overlap and two passes, about three times as long.</summary>
    [ObservableProperty]
    private bool _drumRemovalHighQuality;

    public bool HasDrumRemovalModel => DrumRemovalModelPath is not null;

    public string DrumRemovalModelName => DrumRemovalModelPath is null ? Strings.DrumRemovalBuiltIn : Path.GetFileName(DrumRemovalModelPath);

    [RelayCommand]
    private void UseBuiltInDrumRemoval() => DrumRemovalModelPath = null;

    /// <summary>Auto-align's tolerance in ms (#180): how far a bar may be from the recording before it gets a pin of its own.</summary>
    [ObservableProperty]
    private double _autoAlignToleranceMs = Drumpilot.Audio.AlignmentAnalysis.DefaultToleranceMs;

    partial void OnAutoAlignToleranceMsChanged(double value)
    {
        if (value is < 5 or > 100)
        {
            AutoAlignToleranceMs = Math.Clamp(value, 5, 100);
            return;
        }
        if (!_loading)
            _store.Save(_store.Load() with { AutoAlignToleranceMs = value });
    }

    public bool IsCustomSound => SelectedSound.Value == ClickSound.Custom;
    public bool IsCustomAccent => SelectedAccentSound.Value == ClickSound.Custom;
    public string CustomSoundName => CustomSoundPath is null ? Strings.NoFileChosen : Path.GetFileName(CustomSoundPath);
    public string CustomAccentName => CustomAccentPath is null ? Strings.NoFileChosen : Path.GetFileName(CustomAccentPath);

    public string PreviewLabel => Audio.IsPlaying ? Strings.PreviewStop : Strings.Preview;

    public string PreviewIcon => Audio.IsPlaying ? "■ " : "▶ ";

    /// <summary>Plays a sample groove with the current settings (count-in, metronome, drums), or stops it.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PreviewAsync()
    {
        if (Audio.IsPlaying || Audio.IsPreparing)
            Audio.Stop();
        else
            await Audio.PlayAsync(SampleSongs.RockGrooveWithFill());
    }

    /// <summary>The tempo trainer's steps (#42), edited in the play view's trainer menu.</summary>
    public TempoTrainerOptions TempoTrainer => new()
    {
        StepBpm = (int)TrainerStepBpm, CleanLoops = (int)TrainerCleanLoops, SlowDownBpm = (int)TrainerSlowDownBpm, BurstPercent = (int)TrainerBurstPercent,
        CleanPerfectPercent = (int)TrainerCleanPerfectPercent, FailedLoops = (int)TrainerFailedLoops,
    };

    /// <summary>The gap click's last mode and patterns (#44), edited in the play view's gap click menu.</summary>
    public GapClickOptions GapClick => new()
    {
        Mode = GapMode, BarsOn = (int)GapBarsOn, BarsOff = (int)GapBarsOff, RandomPercent = (int)GapRandomPercent, Beats = GapBeats,
    };

    /// <summary>The mode G switches on (never Off).</summary>
    [ObservableProperty]
    private Drumpilot.Core.Practice.GapClickMode _gapMode;

    [ObservableProperty]
    private decimal _gapBarsOn;

    [ObservableProperty]
    private decimal _gapBarsOff;

    [ObservableProperty]
    private decimal _gapRandomPercent;

    [ObservableProperty]
    private Drumpilot.Core.Practice.GapBeats _gapBeats;

    [ObservableProperty]
    private decimal _trainerStepBpm;

    [ObservableProperty]
    private decimal _trainerCleanLoops;

    [ObservableProperty]
    private decimal _trainerSlowDownBpm;

    [ObservableProperty]
    private decimal _trainerBurstPercent;

    /// <summary>Failed loops at one tempo before the slow-down (#56: 10).</summary>
    [ObservableProperty]
    private decimal _trainerFailedLoops;

    /// <summary>Practice shows the counters, the score and the run summary (#46); off = the coloured notes only. Saved.</summary>
    [ObservableProperty]
    private bool _scoring = true;

    /// <summary>A clean loop round needs at least this share of Perfect notes, in % (#131).</summary>
    [ObservableProperty]
    private decimal _trainerCleanPerfectPercent;

    // Built on the saved settings: what this page does not edit (a plug-in's state, #110) stays.
    public DrumPlaybackSettings DrumPlayback => _store.Load().DrumPlayback with
    {
        Enabled = DrumsEnabled, Volume = (float)(DrumsVolume / 100), SoundFontPath = SoundFontPath, BandEnabled = BandEnabled, BandVolume = (float)(BandVolume / 100),
        BackingEnabled = BackingEnabled, BackingVolume = (float)(BackingVolume / 100),
        KitEnabled = KitEnabled, KitVolume = (float)(KitVolume / 100), KitPath = KitPath,
        KitOwnSounds = KitOwnSounds, KitSoundsPath = KitSoundsPath, KitOwnInstance = KitOwnInstance,
    };

    public MetronomeSettings Metronome => new()
    {
        Enabled = MetronomeEnabled,
        Sound = SelectedSound.Value,
        AccentSound = SelectedAccentSound.Value,
        Subdivision = SelectedSubdivision.Value,
        Volume = (float)(MetronomeVolume / 100),
        CountInBars = SelectedCountIn.Value,
        SpokenCountIn = SpokenCountIn,
        CountInEveryLoop = CountInEveryLoop,
        CustomSoundPath = CustomSoundPath,
        CustomAccentPath = CustomAccentPath,
    };

    // Every change is saved at once and reaches the next play (the volume reaches the running one).
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is nameof(TrainerStepBpm) or nameof(TrainerCleanLoops) or nameof(TrainerSlowDownBpm) or nameof(TrainerBurstPercent)
            or nameof(TrainerCleanPerfectPercent) or nameof(TrainerFailedLoops))
        {
            _store.Save(_store.Load() with { TempoTrainer = TempoTrainer });
            return;
        }
        if (!_loading && e.PropertyName is nameof(DrumRemovalModelPath) or nameof(DrumRemovalHighQuality))
        {
            _store.Save(_store.Load() with { DrumRemoval = new DrumRemovalSettings { ModelPath = DrumRemovalModelPath, HighQuality = DrumRemovalHighQuality } });
            return;
        }
        if (!_loading && e.PropertyName is nameof(Scoring))
        {
            _store.Save(_store.Load() with { Scoring = Scoring });
            return;
        }
        if (!_loading && e.PropertyName is nameof(GapMode) or nameof(GapBarsOn) or nameof(GapBarsOff) or nameof(GapRandomPercent) or nameof(GapBeats))
        {
            _store.Save(_store.Load() with { GapClick = GapClick });
            return;
        }
        if (_loading || e.PropertyName is null || !SavedProperties.Contains(e.PropertyName))
            return;
        var (metronome, drums) = (Metronome, DrumPlayback);
        _store.Save(_store.Load() with { Metronome = metronome, DrumPlayback = drums });
        Audio.MetronomeSettingsChanged(metronome);
        Audio.DrumPlaybackSettingsChanged(drums);
        if (e.PropertyName == nameof(KitEnabled) && KitEnabled)
            _ = Audio.StartKitAsync(); // saved first: it reads the setting
        if (e.PropertyName is nameof(KitPath) or nameof(SoundFontPath) or nameof(KitOwnSounds) or nameof(KitSoundsPath) or nameof(KitOwnInstance)
            || e.PropertyName == nameof(KitEnabled) && Audio.Engine is not null)
            Audio.KitSourceChanged();
        LinkVolumes(e.PropertyName);
    }

    // #200: one plug-in instance plays the song's drums and the kit: their volumes are one (moving either moves both).
    private void LinkVolumes(string changed)
    {
        if (KitVolume == DrumsVolume || !DrumPlayback.SharesPlugin())
            return;
        if (changed == nameof(DrumsVolume))
            KitVolume = DrumsVolume;
        else
            DrumsVolume = KitVolume; // a Kit volume change, or the instance became shared
    }

    private static readonly HashSet<string> SavedProperties =
    [
        nameof(SelectedSound), nameof(SelectedAccentSound), nameof(SelectedSubdivision), nameof(SelectedCountIn),
        nameof(MetronomeEnabled), nameof(SpokenCountIn), nameof(CountInEveryLoop), nameof(MetronomeVolume), nameof(CustomSoundPath), nameof(CustomAccentPath),
        nameof(DrumsEnabled), nameof(DrumsVolume), nameof(SoundFontPath), nameof(BandEnabled), nameof(BandVolume), nameof(BackingEnabled), nameof(BackingVolume),
        nameof(KitEnabled), nameof(KitVolume), nameof(KitPath), nameof(KitOwnSounds), nameof(KitSoundsPath), nameof(KitOwnInstance),
    ];
}

/// <summary>A VST3 instrument to choose as the drum sounds (#110).</summary>
public sealed record VstOption(string Name, string Path, System.Windows.Input.ICommand Command);
