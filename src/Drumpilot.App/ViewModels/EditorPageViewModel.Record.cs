using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// Recording from the kit (#72): Record (Ctrl+R) plays the song from the cursor bar after a count-in, with the metronome on, and
/// records the hits until it is stopped; past the song's end empty bars play on. The hits are timed as in judging (the MIDI input
/// latency and fine tune), quantized to the editor's grid (a beat whose hits fit triplets clearly better becomes a triplet beat) and
/// written into the bars as one undo step: Replace rewrites the time the take passed (the existing drums are silent while it
/// records), Add keeps what is there (and plays it, to overdub). The editor then shows the take's first bar.
/// </summary>
public sealed partial class EditorPageViewModel
{
    /// <summary>Empty bars after the song while recording, so a take can go on past its end.</summary>
    public const int RecordExtraBars = 64;

    private static readonly CompositeFormat RecordingFormat = CompositeFormat.Parse(Strings.EditorTakeRecording);
    private static readonly CompositeFormat RecordedFormat = CompositeFormat.Parse(Strings.EditorTakeRecorded);
    private static readonly CompositeFormat RecordedOneFormat = CompositeFormat.Parse(Strings.EditorTakeRecordedOne);
    private static readonly CompositeFormat ClearedFormat = CompositeFormat.Parse(Strings.EditorTakeCleared);
    private static readonly CompositeFormat BarFormat = CompositeFormat.Parse(Strings.EditorTakeBar);
    private static readonly CompositeFormat BarsFormat = CompositeFormat.Parse(Strings.EditorTakeBars);

    private readonly List<TakeHit> _take = [];
    private long _takeFrom;
    private double _takeIntroTicks; // the drumless intro in front of the song while it plays with its recording (#158)
    private double? _takeStop;
    private double _takeHeard;
    private bool _takeReplaces;

    public string RecordTip { get; private set; } = "";

    /// <summary>A take is being recorded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordLabel))]
    private bool _isRecording;

    /// <summary>Add (overdub) instead of Replace: the take's hits join the notes that are there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordLabel))]
    private bool _recordAdds;

    public string RecordLabel => IsRecording ? Strings.EditorStop : RecordAdds ? Strings.EditorOverdub : Strings.EditorRecord;

    private string TakeMode => _takeReplaces ? Strings.EditorRecordReplace : Strings.EditorOverdub;

    /// <summary>The take so far, or what the last take did.</summary>
    [ObservableProperty]
    private string _recordStatus = "";

    [RelayCommand]
    private void RecordReplace() => RecordAdds = false;

    [RelayCommand]
    private void RecordAdd() => RecordAdds = true;

    /// <summary>Ctrl+R: records a take from the cursor bar, or stops the take.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Record()
    {
        if (IsRecording)
        {
            StopRecording();
            return Task.CompletedTask;
        }
        return RecordAsync();
    }

    private void StopRecording()
    {
        if (!IsRecording || Audio is null)
            return;
        _takeStop = Audio.IsPlaying ? Audio.HeardTick() - _takeIntroTicks : null; // null: cancelled before it began (#234)
        Audio.Stop();
    }

    private async Task RecordAsync()
    {
        if (Audio is null)
            return;
        // As step input: without a kit it says so and records anyway (a kit plugged in now, or the dev bridge's hits).
        var kit = _midi is not null && await _midi.EnsureOpenAsync();
        if (IsPlaying || Audio.IsPreparing)
            Audio.Stop();
        EndKitStep();
        EndStroke();

        _takeReplaces = !RecordAdds;
        var played = SongToPlay(KitTake.ForPlayback(Song, _takeReplaces, RecordExtraBars));
        var timeline = new Timeline(played);
        if (timeline.Measures.FirstOrDefault(m => m.WrittenIndex == MeasureIndex + _introBars) is not { } bar)
            return;
        _takeIntroTicks = timeline.Measures.FirstOrDefault(m => m.WrittenIndex == _introBars)?.StartTick ?? 0;
        _takeFrom = bar.StartTick - (long)_takeIntroTicks;
        _take.Clear();
        _takeStop = null;
        _takeHeard = _takeFrom;
        RecordStatus = kit ? string.Format(CultureInfo.CurrentCulture, RecordingFormat, TakeMode, 0) : Strings.PlayNoKit;
        IsRecording = true;

        var looping = IsLooping;
        _followBars = true;
        _playingHere = true;
        var run = ++_playRun;
        Audio.TempoFactor = 1;
        var saved = Audio.SavedMetronome;
        var starts = Audio.Starts;
        try
        {
            await Audio.PlayAsync(played, bar.StartTick, null, loop: false, saved with { Enabled = true, CountInBars = Math.Max(1, saved.CountInBars) });
        }
        finally
        {
            if (run == _playRun)
            {
                _playingHere = false;
                _followBars = false;
                OnPropertyChanged(nameof(IsPlaying));
                PlayStep = -1;
            }
            IsRecording = false;
            IsLooping = looping;
            if (Audio.Starts != starts)
                FinishTake();
            else
            {
                _take.Clear(); // #234: cancelled, or the output did not start: the bars keep their notes
                RecordStatus = Strings.EditorTakeNothing;
            }
        }
    }

    /// <summary>A hit while recording (UI thread), at its song tick with the intro in front.</summary>
    internal void RecordHit(double playedTick, MappedPad pad, int midiNote, int velocity)
    {
        if (!IsRecording)
            return;
        var dynamic = _midi?.Profile.Find(midiNote)?.DynamicOf(velocity) ?? Dynamic.Normal;
        _take.Add(new TakeHit(playedTick - _takeIntroTicks, new Note(0, pad.Instrument, pad.Zone, dynamic, pad.Articulation), velocity));
        RecordStatus = string.Format(CultureInfo.CurrentCulture, RecordingFormat, TakeMode, _take.Count);
    }

    // Where the take is heard now (updated every frame while it plays), for a take that ends without Stop.
    private void HeardWhileRecording(double playedTick)
    {
        if (IsRecording)
            _takeHeard = Math.Max(_takeHeard, playedTick - _takeIntroTicks);
    }

    /// <summary>The take into the song, as one undo step; the editor shows its first bar.</summary>
    internal void FinishTake()
    {
        var until = _takeStop ?? Math.Max(_takeHeard, _take.Count > 0 ? _take.Max(h => h.Tick) : _takeFrom);
        var take = KitTake.Apply(Song, _take, _takeFrom, until, Resolution, Triplets, _takeReplaces);
        _take.Clear();
        if (take.Notes == 0 && ReferenceEquals(take.Song, Song))
        {
            RecordStatus = Strings.EditorTakeNothing;
            return;
        }
        // The new notes decide whether a beat is straight or triplet.
        for (var bar = take.FirstBar; bar <= take.LastBar; bar++)
            _toggledBeats.Remove(bar);
        _cursorOffset = 0;
        _editor.Replace(take.Song, take.FirstBar);
        var bars = take.FirstBar == take.LastBar
            ? string.Format(CultureInfo.CurrentCulture, BarFormat, take.FirstBar + 1)
            : string.Format(CultureInfo.CurrentCulture, BarsFormat, take.FirstBar + 1, take.LastBar + 1);
        // Replace without hits clears the time it passed.
        RecordStatus = take.Notes switch
        {
            0 => string.Format(CultureInfo.CurrentCulture, ClearedFormat, bars),
            1 => string.Format(CultureInfo.CurrentCulture, RecordedOneFormat, bars),
            _ => string.Format(CultureInfo.CurrentCulture, RecordedFormat, take.Notes, bars),
        };
    }

    /// <summary>Starts a take as if Record ran, without audio (tests): from the cursor bar, Replace or Add as chosen.</summary>
    internal void BeginTakeForTest()
    {
        _takeReplaces = !RecordAdds;
        _takeFrom = new Timeline(Song).Measures.First(m => m.WrittenIndex == MeasureIndex).StartTick;
        _takeIntroTicks = 0;
        _take.Clear();
        _takeStop = null;
        _takeHeard = _takeFrom;
        IsRecording = true;
    }

    /// <summary>Ends a take started with <see cref="BeginTakeForTest"/> at <paramref name="stopTick"/>.</summary>
    internal void EndTakeForTest(double stopTick)
    {
        _takeStop = stopTick;
        IsRecording = false;
        FinishTake();
    }
}
