using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// Step input from the kit (#84): with kit input on, a hit sets its pad's note at the cursor step (zone and open hi-hat from the
/// mapping, ghost / normal / accent from the velocity) and the cursor moves to the next step; hits within
/// <see cref="ChordMs"/> of the step's first hit are a chord on the same step. Each step is one undo step. At the end of the last
/// bar a new bar is added. The timing between steps does not matter; recording in time is #72 (EditorPageViewModel.Record.cs).
/// </summary>
public sealed partial class EditorPageViewModel
{
    /// <summary>Hits this close to the first hit of a step belong to the same step (a chord, or a module's flam of two pads).</summary>
    public const double ChordMs = 50;

    private static readonly CompositeFormat KitLastFormat = CompositeFormat.Parse(Strings.EditorKitLast);
    private static readonly CompositeFormat KitUnmappedFormat = CompositeFormat.Parse(Strings.EditorKitUnmapped);

    private MidiService? _midi;
    private IDisposable? _kitStep;
    private long _kitStepTimestamp;
    private (int Measure, long Offset)? _kitStepAt;

    /// <summary>Whether the editor is the page on screen (kit hits elsewhere must not edit); set by the main window.</summary>
    public Func<bool> IsCurrent { get; set; } = () => true;

    public string KitInputTip { get; }

    /// <summary>Step input on or off (Ctrl+Shift+K).</summary>
    [ObservableProperty]
    private bool _isKitInput;

    [ObservableProperty]
    private string _kitInputStatus = "";

    /// <summary>Listens to the kit (the MIDI service of the settings); hits arrive on the driver thread and are posted to the UI.</summary>
    public void UseKit(MidiService midi, Action<Action> post)
    {
        _midi = midi;
        midi.KitEventReceived += e =>
        {
            // #72: a take reads the audio clock right away, on the driver thread, as judging does.
            if (IsRecording && e.Kind == KitEventKind.Hit && e.Played is { } pad
                && Audio?.HitTick(e.Timestamp, midi.InputLatencyMs, midi.Latency.FineTuneMs) is { } tick)
                post(() => RecordHit(tick, pad, e.Note, e.Velocity));
            else if (IsKitInput && e.Kind == KitEventKind.Hit)
                post(() => KitHit(e));
        };
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ToggleKitInput() => IsKitInput = !IsKitInput;

    partial void OnIsKitInputChanged(bool value)
    {
        EndKitStep();
        KitInputStatus = value ? Strings.EditorKitHint : "";
        if (value && _midi is { } midi)
            _ = CheckKitAsync(midi);
    }

    private async Task CheckKitAsync(MidiService midi)
    {
        if (!await midi.EnsureOpenAsync() && IsKitInput)
            KitInputStatus = Strings.PlayNoKit;
    }

    /// <summary>A hit from the kit (UI thread).</summary>
    internal void KitHit(KitEvent e)
    {
        if (!IsKitInput || IsPlaying || !IsCurrent())
            return;
        if (e.Played is not { } pad)
        {
            KitInputStatus = string.Format(CultureInfo.CurrentCulture, KitUnmappedFormat, e.Note);
            return;
        }
        var chord = _kitStepAt is not null && (e.Timestamp - _kitStepTimestamp) * 1000.0 / Stopwatch.Frequency <= ChordMs;
        if (!chord)
        {
            EndKitStep();
            _kitStepTimestamp = e.Timestamp;
            _kitStepAt = (_editor.MeasureIndex, Offset(CursorStep));
            _kitStep = _editor.BeginStroke();
        }
        var (measure, offset) = _kitStepAt!.Value;
        var dynamic = _midi?.Profile.Find(e.Note)?.DynamicOf(e.Velocity) ?? Dynamic.Normal;
        var note = new Note(offset, pad.Instrument, pad.Zone, dynamic, pad.Articulation);

        // A chord hit may come after the cursor moved on into the next bar: write into the step's bar, then come back.
        var current = (_editor.MeasureIndex, _cursorOffset);
        _editor.GoTo(measure);
        _editor.SetNote(pad.Instrument, offset, on: false);
        _editor.SetNote(pad.Instrument, offset, on: true, note);
        _cursorInstrument = pad.Instrument;
        if (chord)
        {
            _editor.GoTo(current.MeasureIndex);
            _cursorOffset = current._cursorOffset;
        }
        else
            AdvanceKitCursor();
        Refresh();
        KitInputStatus = string.Format(CultureInfo.CurrentCulture, KitLastFormat, NoteText.Instrument(pad.Instrument), DynamicText(dynamic));
    }

    // The next step; past the last step the next bar, past the last bar a new one (step input writes on).
    private void AdvanceKitCursor()
    {
        if (CursorStep + 1 < StepCount)
        {
            _cursorOffset = Offset(CursorStep + 1);
            return;
        }
        if (_editor.MeasureIndex < Song.Measures.Count - 1)
            _editor.NextMeasure();
        else
            _editor.AddMeasure(); // part of this step's undo
        _cursorOffset = 0;
    }

    private static string DynamicText(Dynamic dynamic) => dynamic switch
    {
        Dynamic.Accent => Strings.NoteAccent,
        Dynamic.Ghost => Strings.NoteGhost,
        _ => Strings.EditorKitNormal,
    };

    /// <summary>Closes the current step's undo group (before undo, when kit input is switched off).</summary>
    private void EndKitStep()
    {
        _kitStep?.Dispose();
        _kitStep = null;
        _kitStepAt = null;
    }
}
