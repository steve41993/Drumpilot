using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// The card shown when Play waits for something (#234): what is being prepared and how far it is, with "Start now" and "Cancel"; or why
/// nothing plays when the audio output does not start. The play view and the main window (for its other pages) each have one.
/// </summary>
/// <param name="cancel">Cancels the preparation (the play view ends its run too).</param>
/// <param name="openAudioSettings">Opens Settings → Audio, from the message about the output.</param>
public sealed partial class PreparationViewModel : ObservableObject
{
    /// <summary>A preparation this short shows no card: it would only flicker.</summary>
    public static readonly TimeSpan ShowAfter = TimeSpan.FromMilliseconds(150);

    private static readonly CompositeFormat StretchFormat = CompositeFormat.Parse(Strings.BackingPreparingProgress);
    private static readonly CompositeFormat DrumSoundsFormat = CompositeFormat.Parse(Strings.PreparingDrumSounds);
    private static readonly CompositeFormat PluginFormat = CompositeFormat.Parse(Strings.PreparingPlugin);

    private readonly AudioService _audio;
    private readonly Action _cancel;
    private readonly Action _openAudioSettings;
    private int _waiting;

    public PreparationViewModel(AudioService audio, Action cancel, Action openAudioSettings)
    {
        (_audio, _cancel, _openAudioSettings) = (audio, cancel, openAudioSettings);
        audio.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AudioService.IsPreparing):
                    _ = ShowSoonAsync();
                    break;
                case nameof(AudioService.PreparationStep):
                    OnPropertyChanged(nameof(Detail));
                    OnPropertyChanged(nameof(IsIndeterminate));
                    OnPropertyChanged(nameof(CanSkip));
                    break;
                case nameof(AudioService.BackingProgress):
                    OnPropertyChanged(nameof(Progress));
                    OnPropertyChanged(nameof(Detail));
                    break;
                case nameof(AudioService.OutputFailed):
                    OnPropertyChanged(nameof(HasFailed));
                    OnPropertyChanged(nameof(ErrorText));
                    OnPropertyChanged(nameof(IsShown));
                    break;
            }
        };
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    private bool _isWaiting;

    /// <summary>The output did not start: the card says why.</summary>
    public bool HasFailed => _audio.OutputFailed;

    public string ErrorText => HasFailed ? _audio.Error ?? "" : "";

    public bool IsShown => IsWaiting || HasFailed;

    /// <summary>"Preparing the backing track for this tempo… 42 %".</summary>
    public string Detail => _audio.PreparationStep switch
    {
        PreparationStep.Output => Strings.PreparingOutput,
        PreparationStep.Clicks => Strings.PreparingClicks,
        PreparationStep.Song => Strings.PreparingSong,
        PreparationStep.Recording => Strings.PreparingRecording,
        PreparationStep.Stretch => string.Format(CultureInfo.CurrentCulture, StretchFormat, _audio.BackingProgress),
        PreparationStep.DrumSounds => string.Format(CultureInfo.CurrentCulture, DrumSoundsFormat, _audio.PreparingName),
        PreparationStep.Plugin => string.Format(CultureInfo.CurrentCulture, PluginFormat, _audio.PreparingName),
        _ => "",
    };

    public double Progress => _audio.BackingProgress;

    /// <summary>Only the stretch knows how far it is.</summary>
    public bool IsIndeterminate => _audio.PreparationStep != PreparationStep.Stretch;

    public bool CanSkip => _audio.CanSkipPreparing;

    /// <summary>"Start now": plays with what is ready, the rest joins.</summary>
    [RelayCommand]
    private void Skip() => _audio.SkipPreparing();

    [RelayCommand]
    private void Cancel() => _cancel();

    [RelayCommand]
    private void Dismiss() => _audio.OutputFailed = false;

    [RelayCommand]
    private void OpenAudioSettings()
    {
        Dismiss();
        _openAudioSettings();
    }

    private async Task ShowSoonAsync()
    {
        var waiting = ++_waiting;
        if (_audio.IsPreparing)
            await Task.Delay(ShowAfter);
        if (waiting == _waiting)
            IsWaiting = _audio.IsPreparing;
    }
}
