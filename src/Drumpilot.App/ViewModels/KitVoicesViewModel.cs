using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;

namespace Drumpilot.App.ViewModels;

/// <summary>An optional voice in the "Voices" menu, checked when the kit has it.</summary>
public sealed partial class VoiceOption(DrumInstrument instrument) : ObservableObject
{
    public DrumInstrument Instrument { get; } = instrument;
    public string Label { get; } = NoteText.Instrument(instrument);

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// The optional voices of the player's kit (#119): a second crash, china, splash, more toms, auxiliaries. One list, saved in the
/// settings and shared by the editor (extra rows) and the mapping (extra rows to map). Songs that use a voice the kit lacks are
/// judged by instrument group, so this is only needed for kits that have those pads.
/// </summary>
public sealed partial class KitVoicesViewModel : ObservableObject
{
    private readonly SettingsStore _store;

    public KitVoicesViewModel(SettingsStore store)
    {
        _store = store;
        var saved = store.Load().KitVoices.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => Enum.TryParse<DrumInstrument>(v, ignoreCase: true, out var i) ? i : (DrumInstrument?)null).ToList();
        Options = Midi.MappingProfile.OptionalPads.Select(p => new VoiceOption(p.Instrument) { IsChecked = saved.Contains(p.Instrument) }).ToList();
        // The menu checks the options itself (two-way); every change is saved and announced.
        foreach (var option in Options)
            option.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(VoiceOption.IsChecked))
                    Save();
            };
    }

    public IReadOnlyList<VoiceOption> Options { get; }

    /// <summary>The checked voices.</summary>
    public IReadOnlyList<DrumInstrument> Voices => Options.Where(o => o.IsChecked).Select(o => o.Instrument).ToList();

    public bool Contains(DrumInstrument instrument) => Options.Any(o => o.IsChecked && o.Instrument == instrument);

    /// <summary>Raised when a voice was added or removed.</summary>
    public event Action? Changed;

    [RelayCommand]
    private void Toggle(DrumInstrument instrument)
    {
        if (Options.FirstOrDefault(o => o.Instrument == instrument) is not { } option)
            return;
        option.IsChecked = !option.IsChecked;
    }

    private void Save()
    {
        _store.Save(_store.Load() with { KitVoices = string.Join(" ", Voices.Select(v => v.ToString().ToLowerInvariant())) });
        OnPropertyChanged(nameof(Voices));
        Changed?.Invoke();
    }
}
