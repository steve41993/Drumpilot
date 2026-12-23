using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Services;

/// <summary>What playback waits for before it starts (#234).</summary>
public enum PreparationStep
{
    None,

    /// <summary>The audio output starts (an ASIO driver takes seconds).</summary>
    Output,

    /// <summary>The metronome's clicks and spoken numbers are made.</summary>
    Clicks,

    /// <summary>The song's recording and its other instruments are looked up and read.</summary>
    Song,

    /// <summary>The recording is decoded.</summary>
    Recording,

    /// <summary>The recording is stretched to the practice tempo (<see cref="AudioService.BackingProgress"/>).</summary>
    Stretch,

    /// <summary>A sample kit is loaded.</summary>
    DrumSounds,

    /// <summary>A VST3 instrument is loaded.</summary>
    Plugin,
}

// #234: playback starts once everything that is heard is ready, and says meanwhile what it waits for.
public sealed partial class AudioService
{
    private TaskCompletionSource? _leave; // ends the wait of the preparation going on: skipped, stopped, or another play
    private bool _skipPreparing;
    private (Song Song, Task Lookup, Task Band)? _coming;
    private Task _backingLoad = Task.CompletedTask;

    /// <summary>Play was pressed and waits for something (<see cref="PreparationStep"/>); <see cref="Stop"/> cancels it.</summary>
    [ObservableProperty]
    private bool _isPreparing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSkipPreparing))]
    private PreparationStep _preparationStep;

    /// <summary>The sample kit or plug-in being loaded (for <see cref="PreparationStep.DrumSounds"/> and <see cref="PreparationStep.Plugin"/>).</summary>
    public string PreparingName { get; private set; } = "";

    /// <summary>Playback can start without what is still missing: it joins once it is ready. Not without the output and the clicks.</summary>
    public bool CanSkipPreparing => PreparationStep is not (PreparationStep.None or PreparationStep.Output or PreparationStep.Clicks);

    /// <summary>The last play did not start because the output did not (<see cref="Error"/> says why).</summary>
    [ObservableProperty]
    private bool _outputFailed;

    /// <summary>How often playback started (a cancelled preparation does not count).</summary>
    public int Starts { get; private set; }

    /// <summary>
    /// The song's recording and instruments are being looked up in the library: playing it waits for <paramref name="lookup"/> (after
    /// which its backing track is set) and, when the band is heard, for <paramref name="band"/>.
    /// </summary>
    public void SongComing(Song song, Task lookup, Task band) => _coming = (song, lookup, band);

    /// <summary>
    /// Waits until <paramref name="song"/> can start with everything that is heard; false when it was cancelled (<see cref="Stop"/>, or
    /// another play) or the output does not start. Completes at once when all is ready. The next <see cref="PlayAsync(Song)"/> starts
    /// without waiting again, also for what was skipped (<see cref="SkipPreparing"/>).
    /// </summary>
    public async Task<bool> PrepareAsync(Song song)
    {
        _skipPreparing = false;
        return await ReadyAsync(song, Begin(), _store.Load().Metronome) is not null;
    }

    /// <summary>Starts now with what is ready; the rest joins later.</summary>
    public void SkipPreparing()
    {
        if (!IsPreparing || !CanSkipPreparing)
            return;
        _skipPreparing = true;
        _leave?.TrySetResult();
    }

    // Another play or a stop: the run before, or its preparation, ends.
    private int Begin()
    {
        var version = ++_playVersion;
        _leave?.TrySetResult();
        _leave = null;
        (IsPreparing, PreparationStep) = (false, PreparationStep.None);
        OutputFailed = false;
        return version;
    }

    private async Task<(AudioEngine Engine, MetronomeSounds Sounds)?> ReadyAsync(Song song, int version, MetronomeSettings settings)
    {
        var leave = _leave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // True while this preparation goes on; a skip only ends the waits for what can be skipped.
        async Task<bool> WaitFor(PreparationStep step, Task work, string name = "")
        {
            if (!work.IsCompleted)
            {
                PreparingName = name;
                PreparationStep = step;
                IsPreparing = true;
                await Task.WhenAny(work, leave.Task);
            }
            return version == _playVersion;
        }
        try
        {
            while (true)
            {
                // Each time round: a driver may have reset meanwhile (then the output starts again).
                var starting = EnsureEngineAsync();
                if (!await WaitFor(PreparationStep.Output, starting))
                    return null;
                var started = await starting;
                if (version != _playVersion)
                    return null; // after a skip the wait above does not end with a cancel any more
                if (started is not { } engine)
                {
                    OutputFailed = true;
                    _skipPreparing = false;
                    return null;
                }
                var making = SoundsAsync(settings, engine.SampleRate);
                if (!await WaitFor(PreparationStep.Clicks, making))
                    return null;
                var sounds = await making;
                if (version != _playVersion)
                    return null;
                if (_output.Engine != engine)
                    continue;
                if (_skipPreparing || Pending(song) is not var (step, work, name))
                    return (engine, sounds);
                if (!await WaitFor(step, work, name))
                    return null;
            }
        }
        finally
        {
            if (version == _playVersion)
                (IsPreparing, PreparationStep) = (false, PreparationStep.None);
        }
    }

    // The next thing the song needs that is heard and not ready yet; null when it can start.
    private (PreparationStep Step, Task Work, string Name)? Pending(Song song)
    {
        if (_coming is var (coming, lookup, band) && ReferenceEquals(coming, song))
        {
            if (!lookup.IsCompleted)
                return (PreparationStep.Song, lookup, "");
            if (!band.IsCompleted && Heard(_bandChannel))
                return (PreparationStep.Song, band, "");
        }
        // #165, #190: a recording still being decoded or stretched would join bars later, wherever the song is by then.
        if (ReferenceEquals(song, _backingSong) && BackingHeard())
        {
            if (BackingPreparing && !_stretch.IsCompleted)
                return (PreparationStep.Stretch, _stretch, "");
            if (!_backingLoad.IsCompleted)
                return (PreparationStep.Recording, _backingLoad, "");
        }
        if (!song.Measures.Any(m => m.Notes.Count > 0))
            return null; // only clicks (the metronome page, the latency test)
        var drumsHeard = Heard(_drumsChannel);
        var kitHeard = _kitEnabled && !_kitMuted;
        foreach (var slot in new[] { drumsHeard ? _songVst : null, kitHeard ? _hitsSlot : null })
            if (slot is { LoadingNow: true, Load.IsCompleted: false, For: { } plugin })
                return (PreparationStep.Plugin, slot.Load, SoundName(plugin.Path));
        foreach (var key in new[] { drumsHeard && _kitTrack.Sounds is null ? _songSounds : null, kitHeard && _kit.Sounds is null ? _hitsSounds : null })
            if (key is { } sounds && _soundLoads.TryGetValue(sounds, out var load) && !load.IsCompleted)
                return (PreparationStep.DrumSounds, load, SoundName(sounds.Source));
        return null;
    }

    private static string SoundName(string path) => Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/'));
}
