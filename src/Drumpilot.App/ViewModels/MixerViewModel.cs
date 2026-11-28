using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// One channel strip of the mixer (#108): volume 0–100 %, mute, and solo where the channel takes part in solo. The values live
/// where they are kept (settings of the playback card, the audio service's session state); the strip only reads and writes them.
/// </summary>
public sealed class MixerStripViewModel(string name, Func<double> getVolume, Action<double> setVolume, Func<bool> getMuted,
    Action<bool> setMuted, Func<bool>? getSolo = null, Action<bool>? setSolo = null) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>False for an instrument of the band (#62): mute and solo only (its own volume comes with #66).</summary>
    public bool HasVolume { get; init; } = true;

    /// <summary>False hides the mute (every strip has one since #166).</summary>
    public bool HasMute { get; init; } = true;

    /// <summary>What the strip is (its name's tooltip); the name by default.</summary>
    public string Tip { get => field ?? Name; init; }

    /// <summary>
    /// Part of a group drawn as one shaded panel (#166): the band and its instruments, the band's volume over them all.
    /// </summary>
    public bool InGroup { get; init; }

    /// <summary>The first strip of the group (the band, the recording) and the last one: the group's rounded ends.</summary>
    public bool GroupStart { get; init; }

    public bool GroupEnd { get; init; }

    /// <summary>Whether the channel is silent whatever the strip says (the notated drums in a Perform run, #167).</summary>
    public Func<bool>? Silenced { private get; init; }

    public bool IsSilenced => Silenced?.Invoke() ?? false;

    /// <summary>Whether the editor's Recording switch sets this level for now (the recording's drums while editing, #158, #166).</summary>
    public Func<bool>? Overridden { private get; init; }

    public bool IsOverridden => Overridden?.Invoke() ?? false;

    /// <summary>A short state under the strip, e.g. the backing track being prepared for the tempo (#190); null for none.</summary>
    public Func<string?>? Status { private get; init; }

    public string? StatusText => Status?.Invoke();

    public double Volume
    {
        get => getVolume();
        set
        {
            setVolume(Math.Clamp(Math.Round(value), 0, 100));
            OnPropertyChanged();
        }
    }

    public bool IsMuted
    {
        get => getMuted();
        set
        {
            setMuted(value);
            OnPropertyChanged();
        }
    }

    /// <summary>Every channel has a solo (#166); a strip made without one hides it.</summary>
    public bool CanSolo => getSolo is not null;

    public bool IsSolo
    {
        get => getSolo?.Invoke() ?? false;
        set
        {
            setSolo?.Invoke(value);
            OnPropertyChanged();
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Volume));
        OnPropertyChanged(nameof(IsMuted));
        OnPropertyChanged(nameof(IsSolo));
        OnPropertyChanged(nameof(IsSilenced));
        OnPropertyChanged(nameof(IsOverridden));
        OnPropertyChanged(nameof(StatusText));
    }
}

/// <summary>
/// The mixer of the play view (#108), unfolding like the Windows volume mixer: a strip per channel. Metronome and drums, and for an
/// imported song the band and each of its instruments (#62).
/// </summary>
public sealed partial class MixerViewModel : ObservableObject
{
    private static readonly System.Text.CompositeFormat PreparingFormat = System.Text.CompositeFormat.Parse(Strings.MixerPreparing);

    private readonly PlaybackSettingsViewModel _playback;
    private readonly AudioService _audio;
    private readonly MixerStripViewModel[] _fixed;

    public MixerViewModel(PlaybackSettingsViewModel playback, AudioService audio)
    {
        (_playback, _audio) = (playback, audio);
        _fixed =
        [
            new MixerStripViewModel(Strings.MixerMetronome,
                () => audio.Mix is { } mix ? Percent(mix.Metronome.Volume) : playback.MetronomeVolume,
                v => Set(m => m with { Metronome = m.Metronome with { Volume = v / 100 } }, () => playback.MetronomeVolume = v),
                () => audio.MetronomeMuted, m => audio.MetronomeMuted = m,
                () => audio.MetronomeSolo, s => audio.MetronomeSolo = s), // #166: every strip has M and S
            // #200: one VST3 instance plays the song's drums and the kit: the Drums and Kit volumes are one (the Kit volume).
            new MixerStripViewModel(Strings.MixerDrums,
                () => audio.VolumesLinked ? playback.KitVolume : audio.Mix is { } mix ? Percent(mix.Drums.Volume) : playback.DrumsVolume,
                v =>
                {
                    if (audio.VolumesLinked)
                        playback.KitVolume = v;
                    else
                        Set(m => m with { Drums = m.Drums with { Volume = v / 100 } }, () => playback.DrumsVolume = v);
                },
                () => audio.DrumsMuted,
                muted =>
                {
                    // #209: the song's mix (or the setting) where you practise; elsewhere a mute for the session.
                    if (audio.IsPracticing)
                        Set(m => m with { Drums = m.Drums with { Muted = muted } }, () => playback.DrumsEnabled = !muted);
                    else
                        audio.OtherDrumsMuted = muted;
                },
                () => audio.DrumsSolo, s => audio.DrumsSolo = s) { Silenced = () => audio.DrumsSilent },
        ];
        Strips = [.. _fixed];
        // The playback card edits the same values.
        playback.PropertyChanged += Refresh;
        audio.PropertyChanged += Refresh;
    }

    public System.Collections.ObjectModel.ObservableCollection<MixerStripViewModel> Strips { get; }

    private static double Percent(double volume) => Math.Round(volume * 100);

    private static readonly System.Text.CompositeFormat BandMemberFormat = System.Text.CompositeFormat.Parse(Strings.MixerBandMemberTip);

    // A library song has its own mix (#66), saved with it; other songs change the default volumes of the settings.
    private void Set(Func<Data.SongMix, Data.SongMix> change, Action toDefaults)
    {
        if (_audio.Mix is { } mix)
            _audio.ChangeMix(change(mix));
        else
            toDefaults();
    }

    /// <summary>The mix is kept with the song (a library item) rather than in the settings.</summary>
    public bool IsSongMix => _audio.Mix is not null;

    /// <summary>Back to the default volumes of the settings, for this song.</summary>
    [RelayCommand]
    private void Reset()
    {
        if (_audio.Mix is null)
            return;
        _audio.ChangeMix(_audio.DefaultMix());
    }

    private bool _hadMix;

    // The song's backing track (#63) after the fixed strips; with other instruments (#62) the band strip and one strip per instrument.
    private void ShowArrangement()
    {
        lock (Strips) // without a UI thread (tests) the band and the backing track can come at once
            Fill();
    }

    private void Fill()
    {
        Strips.Clear();
        foreach (var strip in _fixed)
            Strips.Add(strip);
        if (_playback.KitEnabled) // #75: the player's own hits
            Strips.Add(new MixerStripViewModel(Strings.MixerKit, () => _playback.KitVolume, v => _playback.KitVolume = v,
                () => _audio.KitMuted, m => _audio.KitMuted = m) { Tip = Strings.MixerKitTip });
        if (_audio.Backing is not null)
            Strips.Add(new MixerStripViewModel(Strings.MixerBacking,
                () => _audio.Mix is { } mix ? Percent(mix.Backing.Volume) : _playback.BackingVolume,
                v => Set(m => m with { Backing = m.Backing with { Volume = v / 100 } }, () => _playback.BackingVolume = v),
                () => _audio.Mix?.Backing.Muted ?? !_playback.BackingEnabled,
                muted => Set(m => m with { Backing = m.Backing with { Muted = muted } }, () => _playback.BackingEnabled = !muted),
                () => _audio.BackingSolo, s => _audio.BackingSolo = s)
            {
                // #166: with a drumless version this is the recording without its drums; they have a strip of their own.
                Tip = _audio.Backing is { HasDrumless: true } ? Strings.MixerBackingTip : Strings.MixerBacking,
                Status = () => _audio.BackingPreparing ? string.Format(System.Globalization.CultureInfo.CurrentCulture, PreparingFormat, _audio.BackingProgress) : null,
            });
        // #157: the recording's own drums, once a drumless version exists; a level of the song's mix (0 % until moved). #166: mute
        // keeps the level; solo plays them alone.
        if (_audio.Backing is { HasDrumless: true })
            Strips.Add(new MixerStripViewModel(Strings.MixerBackingDrums, () => Percent(_audio.Mix?.BackingDrums ?? 0),
                v => Set(m => m with { BackingDrums = v / 100 }, () => { }), () => _audio.BackingDrumsMuted, m => _audio.BackingDrumsMuted = m,
                () => _audio.BackingDrumsSolo, s => _audio.BackingDrumsSolo = s)
            {
                Tip = Strings.MixerBackingDrumsTip, Overridden = () => _audio.BackingPart != BackingPart.Mix,
            });
        if (_audio.Arrangement is not { } arrangement)
            return;
        Strips.Add(new MixerStripViewModel(Strings.MixerBand,
            () => _audio.Mix is { } mix ? Percent(mix.Band.Volume) : _playback.BandVolume,
            v => Set(m => m with { Band = m.Band with { Volume = v / 100 } }, () => _playback.BandVolume = v),
            () => _audio.Mix?.Band.Muted ?? !_playback.BandEnabled,
            muted => Set(m => m with { Band = m.Band with { Muted = muted } }, () => _playback.BandEnabled = !muted),
            () => _audio.BandSolo, s => _audio.BandSolo = s) { InGroup = true, GroupStart = true, GroupEnd = arrangement.Tracks.Count == 0, Tip = Strings.MixerBandTip });
        // Each instrument: its own volume within the band in a song's mix (#66), mute and solo.
        foreach (var track in arrangement.Tracks)
            Strips.Add(new MixerStripViewModel(track.Name, () => Percent(_audio.TrackVolume(track.Index)), v => _audio.SetTrackVolume(track.Index, v / 100),
                () => _audio.IsTrackMuted(track.Index), m => _audio.SetTrackMuted(track.Index, m),
                () => _audio.IsTrackSolo(track.Index), s => _audio.SetTrackSolo(track.Index, s))
            {
                HasVolume = _audio.Mix is not null, InGroup = true, GroupEnd = track.Index == arrangement.Tracks[^1].Index,
                Tip = string.Format(System.Globalization.CultureInfo.CurrentCulture, BandMemberFormat, track.Name),
            });
    }

    [ObservableProperty]
    private bool _isOpen;

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    private void Refresh(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AudioService.Arrangement) or nameof(AudioService.Backing) or nameof(PlaybackSettingsViewModel.KitEnabled)
            || (e.PropertyName is nameof(AudioService.Mix) && _hadMix != IsSongMix))
        {
            _hadMix = IsSongMix;
            OnPropertyChanged(nameof(IsSongMix));
            ShowArrangement();
            return;
        }
        foreach (var strip in Strips)
            strip.Refresh();
    }
}
