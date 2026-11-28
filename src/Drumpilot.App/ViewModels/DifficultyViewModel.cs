using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Judging;

namespace Drumpilot.App.ViewModels;

/// <summary>A difficulty button: the preset, its label and its windows ("±40 / ±65 ms").</summary>
public sealed partial class DifficultyOption(Difficulty difficulty, string label, string windows) : ObservableObject
{
    public Difficulty Difficulty { get; } = difficulty;
    public string Label { get; } = label;
    public string Windows { get; } = windows;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// The difficulty of judging (#31): one global choice, shared by the play view's selector and Settings → Practice, saved in the
/// settings. Custom has its own windows; they are kept in order (Perfect &lt; Early/Late &lt; missed beyond).
/// </summary>
public sealed partial class DifficultyViewModel : ObservableObject
{
    public const double MinMs = 5;
    public const double MaxMs = 300;

    private static readonly CompositeFormat WindowsFormat = CompositeFormat.Parse(Strings.DifficultyWindows);
    private readonly SettingsStore _store;

    public DifficultyViewModel(SettingsStore store)
    {
        _store = store;
        var practice = store.Load().Practice;
        _difficulty = practice.Difficulty;
        _customPerfectMs = practice.CustomPerfectMs;
        _customHitMs = practice.CustomHitMs;
        _customMissedBeyondMs = practice.CustomMissedBeyondMs;
        _songStrictness = practice.SongStrictness;
        _techniqueStrictness = practice.TechniqueStrictness;
        Options =
        [
            Option(Difficulty.Easy, Strings.PlayDifficultyEasy),
            Option(Difficulty.Normal, Strings.PlayDifficultyNormal),
            Option(Difficulty.Hard, Strings.PlayDifficultyHard),
            Option(Difficulty.Pro, Strings.PlayDifficultyPro),
            new(Difficulty.Custom, Strings.DifficultyCustom, ""),
        ];
        UpdateOptions();
    }

    private static DifficultyOption Option(Difficulty difficulty, string label)
    {
        var s = JudgingSettings.Of(difficulty)!;
        return new DifficultyOption(difficulty, label, Windows(s));
    }

    private static string Windows(JudgingSettings s) => string.Format(CultureInfo.CurrentCulture, WindowsFormat, s.PerfectMs, s.HitMs, s.MissedBeyondMs);

    public IReadOnlyList<DifficultyOption> Options { get; }

    /// <summary>Raised when the windows change (the play view re-judges what is ahead).</summary>
    public event Action? Changed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom), nameof(Label), nameof(Settings), nameof(WindowsText))]
    private Difficulty _difficulty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Settings), nameof(WindowsText))]
    private double _customPerfectMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Settings), nameof(WindowsText))]
    private double _customHitMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Settings), nameof(WindowsText))]
    private double _customMissedBeyondMs;

    public bool IsCustom => Difficulty == Difficulty.Custom;

    /// <summary>Strictness for songs (default lenient: the instrument group counts, #47).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSongStrict))]
    private Strictness _songStrictness;

    /// <summary>Strictness for techniques (default strict: the exact pad and zone, #47).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTechniqueStrict))]
    private Strictness _techniqueStrictness;

    public bool IsSongStrict
    {
        get => SongStrictness == Strictness.Strict;
        set => SongStrictness = value ? Strictness.Strict : Strictness.Lenient;
    }

    public bool IsTechniqueStrict
    {
        get => TechniqueStrictness == Strictness.Strict;
        set => TechniqueStrictness = value ? Strictness.Strict : Strictness.Lenient;
    }

    /// <summary>The strictness of a practice type.</summary>
    public Strictness StrictnessFor(bool technique) => technique ? TechniqueStrictness : SongStrictness;

    /// <summary>Sets the strictness of a practice type (the play view's switch, for the type of the item it plays).</summary>
    public void SetStrictness(bool technique, Strictness strictness)
    {
        if (technique)
            TechniqueStrictness = strictness;
        else
            SongStrictness = strictness;
    }

    [RelayCommand]
    private void SetSongStrictness(Strictness strictness) => SongStrictness = strictness;

    [RelayCommand]
    private void SetTechniqueStrictness(Strictness strictness) => TechniqueStrictness = strictness;

    partial void OnSongStrictnessChanged(Strictness value) => Save();

    partial void OnTechniqueStrictnessChanged(Strictness value) => Save();

    public string Label => LabelOf(Difficulty);

    /// <summary>The label of a preset ("Normal"), as runs store it.</summary>
    public string LabelOf(Difficulty difficulty) => Options.First(o => o.Difficulty == difficulty).Label;

    /// <summary>The windows judging uses now.</summary>
    public JudgingSettings Settings => Practice.Judging;

    /// <summary>"Perfect ±40 ms · Early/Late ±65 ms · missed beyond 125 ms" for the current choice.</summary>
    public string WindowsText => Windows(Settings);

    private PracticeSettings Practice => new()
    {
        Difficulty = Difficulty,
        CustomPerfectMs = CustomPerfectMs,
        CustomHitMs = CustomHitMs,
        CustomMissedBeyondMs = CustomMissedBeyondMs,
        SongStrictness = SongStrictness,
        TechniqueStrictness = TechniqueStrictness,
    };

    [RelayCommand]
    private void Select(Difficulty difficulty) => Difficulty = difficulty;

    /// <summary>The next preset (D in the play view), Custom included.</summary>
    public void Cycle() => Difficulty = (Difficulty)(((int)Difficulty + 1) % Options.Count);

    partial void OnDifficultyChanged(Difficulty value) => Save();

    partial void OnCustomPerfectMsChanged(double value) => Normalize();

    partial void OnCustomHitMsChanged(double value) => Normalize();

    partial void OnCustomMissedBeyondMsChanged(double value) => Normalize();

    // Keeps the custom windows in range and in order, then saves.
    private void Normalize()
    {
        var perfect = Math.Clamp(Math.Round(CustomPerfectMs), MinMs, MaxMs - 2);
        var hit = Math.Clamp(Math.Round(CustomHitMs), perfect + 1, MaxMs - 1);
        var missed = Math.Clamp(Math.Round(CustomMissedBeyondMs), hit + 1, MaxMs);
        if (perfect != CustomPerfectMs || hit != CustomHitMs || missed != CustomMissedBeyondMs)
        {
            // Setting the fields calls this again with values that are already in order.
            CustomPerfectMs = perfect;
            CustomHitMs = hit;
            CustomMissedBeyondMs = missed;
            return;
        }
        Save();
    }

    private void Save()
    {
        _store.Save(_store.Load() with { Practice = Practice });
        UpdateOptions();
        Changed?.Invoke();
    }

    private void UpdateOptions()
    {
        foreach (var o in Options)
            o.IsSelected = o.Difficulty == Difficulty;
    }
}
