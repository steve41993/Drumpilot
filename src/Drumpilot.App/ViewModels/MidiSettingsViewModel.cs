using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.ViewModels;

/// <summary>A MIDI input in the device list; the saved port stays listed while it is not connected.</summary>
public sealed partial class MidiPortOption(string name, bool isMissing) : ObservableObject
{
    private static readonly CompositeFormat MissingFormat = CompositeFormat.Parse(Strings.MidiPortMissing);

    public string Name { get; } = name;
    public bool IsMissing { get; } = isMissing;
    public string Label => IsMissing ? string.Format(CultureInfo.CurrentCulture, MissingFormat, Name) : Name;

    /// <summary>Drumpilot receives from this port (green dot).</summary>
    [ObservableProperty]
    private bool _isOpen;
}

/// <summary>One line of the hit monitor: "19:24:07.512 note 38 vel 96 → Snare · head".</summary>
public sealed record HitMonitorEntry(string Time, string Message, string? Target, bool IsUnmapped, int? Controller = null)
{
    public string TargetText => Target is null ? "" : "→ " + Target;
}

/// <summary>
/// The "MIDI input" card of mockup 08 (#24): device choice, connection status and the live hit monitor (notes with velocity and
/// mapped pad, chokes, controllers such as the hi-hat pedal; clock and note-offs are left out).
/// </summary>
public sealed partial class MidiSettingsViewModel : ObservableObject
{
    public const int MonitorCapacity = 200;
    public const int HiHatPedalController = 4;

    private static readonly CompositeFormat NoteFormat = CompositeFormat.Parse(Strings.MidiMonitorNote);
    private static readonly CompositeFormat AftertouchFormat = CompositeFormat.Parse(Strings.MidiMonitorAftertouch);
    private static readonly CompositeFormat ControllerFormat = CompositeFormat.Parse(Strings.MidiMonitorController);
    private static readonly CompositeFormat NotConnectedFormat = CompositeFormat.Parse(Strings.MidiNotConnected);
    private static readonly CompositeFormat InUseFormat = CompositeFormat.Parse(Strings.MidiInUse);
    private static readonly CompositeFormat FailedFormat = CompositeFormat.Parse(Strings.MidiOpenFailed);

    private readonly MidiService _midi;
    private readonly Action<Action> _post;
    private bool _populating;

    /// <param name="post">Runs an action on the UI thread (messages arrive on the driver's thread).</param>
    public MidiSettingsViewModel(MidiService midi, Action<Action> post)
    {
        _midi = midi;
        _post = post;
        // #226: a moving pedal shows as one line anyway, so a controller's stream reaches the UI thread as its latest message only.
        var controllers = new LatestOnUi<MidiMessage>?[128];
        midi.MessageReceived += message =>
        {
            if (message.Kind == MidiMessageKind.ControlChange)
                (controllers[message.Note & 0x7F] ??= new LatestOnUi<MidiMessage>(post, m => Show(m))).Set(message);
            else if (message.Kind is MidiMessageKind.NoteOn or MidiMessageKind.PolyAftertouch)
            {
                var pedal = midi.Kit.Pedal; // where the pedal was at this message (the kit reads it after this event)
                _post(() => Show(message, pedal));
            }
        };
    }

    [ObservableProperty]
    private IReadOnlyList<MidiPortOption> _ports = [];

    [ObservableProperty]
    private MidiPortOption? _selectedPort;

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private bool _isConnected;

    /// <summary>Newest first.</summary>
    public ObservableCollection<HitMonitorEntry> Monitor { get; } = [];

    public bool IsLoaded { get; private set; }

    /// <summary>Lists the inputs, opens the saved one and loads its mapping profile; called when the MIDI tab is first shown.</summary>
    public async Task LoadAsync()
    {
        IsLoaded = true;
        await RefreshAsync();
        if (SelectedPort is null)
            await _midi.LoadDeviceProfileAsync();
    }

    /// <summary>Looks for inputs again (module plugged in, splitter started) and reopens the chosen one if it is closed.</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        var names = _midi.GetPortNames();
        var chosen = SelectedPort?.Name ?? _midi.SavedPort;
        var ports = names.Distinct().Select(n => new MidiPortOption(n, false)).ToList();
        if (chosen is not null && !names.Contains(chosen))
            ports.Add(new MidiPortOption(chosen, true));
        _populating = true;
        try
        {
            Ports = ports;
            SelectedPort = ports.FirstOrDefault(p => p.Name == chosen);
        }
        finally
        {
            _populating = false;
        }
        if (SelectedPort is null)
            ShowHint();
        else if (_midi.OpenPort == SelectedPort.Name)
            ShowConnected();
        else if (_midi.IsDisconnected)
            ShowDisconnected(); // the user freed it: Refresh does not take it back (#120)
        else
            await OpenAsync(SelectedPort);
    }

    /// <summary>Opens the chosen input again after Disconnect, or after the module was switched on (#120).</summary>
    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (SelectedPort is { } port)
            await OpenAsync(port);
    }

    /// <summary>Closes the input, so other apps can use it; it stays closed until Connect (#120).</summary>
    [RelayCommand]
    private void Disconnect()
    {
        _midi.Disconnect();
        ShowDisconnected();
    }

    private void ShowDisconnected()
    {
        Status = Strings.MidiDisconnected;
        HasError = false;
        UpdateConnected();
    }

    [RelayCommand]
    private void ClearMonitor() => Monitor.Clear();

    partial void OnSelectedPortChanged(MidiPortOption? value)
    {
        if (!_populating && value is not null)
            _ = OpenAsync(value);
    }

    private async Task OpenAsync(MidiPortOption port)
    {
        try
        {
            await _midi.OpenAsync(port.Name);
            ShowConnected();
        }
        catch (MidiInputException e)
        {
            var format = e.Error switch
            {
                MidiInputError.NotFound => NotConnectedFormat,
                MidiInputError.InUse => InUseFormat,
                _ => FailedFormat,
            };
            Status = string.Format(CultureInfo.CurrentCulture, format, e.Port, e.Detail);
            HasError = true;
            UpdateConnected();
        }
    }

    private void ShowConnected()
    {
        Status = Strings.MidiConnected;
        HasError = false;
        UpdateConnected();
    }

    private void ShowHint()
    {
        Status = Ports.Count == 0 ? Strings.MidiNoPorts : Strings.MidiChoosePort;
        HasError = false;
        UpdateConnected();
    }

    private void UpdateConnected()
    {
        foreach (var port in Ports)
            port.IsOpen = port.Name == _midi.OpenPort;
        IsConnected = _midi.OpenPort is not null;
    }

    private void Show(MidiMessage message, int? pedal = null)
    {
        var time = _midi.LocalTime(message.Timestamp).ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var pad = _midi.Profile.Map(message.Note);
        HitMonitorEntry entry;
        switch (message.Kind)
        {
            case MidiMessageKind.NoteOn:
                entry = new(time, Format(NoteFormat, message), pad is null ? Strings.MidiUnmapped : PadText(pad) + PedalSuffix(pad, pedal), pad is null);
                break;
            case MidiMessageKind.PolyAftertouch:
                entry = new(time, Format(AftertouchFormat, message),
                    pad is null ? Strings.MidiUnmapped : NoteText.Instrument(pad.Instrument) + " · " + Strings.MidiChoke, pad is null);
                break;
            default:
                entry = new(time, Format(ControllerFormat, message), message.Note == HiHatPedalController ? Strings.MidiHiHatPedal : null, false, message.Note);
                // A moving pedal sends a stream of values: keep one line per controller while it moves.
                if (Monitor.Count > 0 && Monitor[0].Controller == message.Note)
                {
                    Monitor[0] = entry;
                    return;
                }
                break;
        }
        Monitor.Insert(0, entry);
        while (Monitor.Count > MonitorCapacity)
            Monitor.RemoveAt(Monitor.Count - 1);
    }

    // #77: a hi-hat hit shows where the pedal was, as judging reads it: " · half-open (pedal 60)".
    private string PedalSuffix(MappedPad pad, int? pedal)
    {
        if (pad.Instrument != DrumInstrument.HiHat || pedal is not { } value)
            return "";
        var state = _midi.Profile.PedalState(value) switch
        {
            HiHatPedalState.Open => Strings.HiHatStateOpen,
            HiHatPedalState.HalfOpen => Strings.HiHatStateHalfOpen,
            _ => Strings.HiHatStateClosed,
        };
        return string.Format(CultureInfo.CurrentCulture, PedalStateFormat, state, value);
    }

    private static readonly CompositeFormat PedalStateFormat = CompositeFormat.Parse(Strings.MidiPedalState);

    private static string Format(CompositeFormat format, MidiMessage message) =>
        string.Format(CultureInfo.CurrentCulture, format, message.Note, message.Value);

    /// <summary>"Snare · head", "Hi-hat · bow · open", "Kick".</summary>
    public static string PadText(MappedPad pad)
    {
        var parts = new List<string> { NoteText.Instrument(pad.Instrument) };
        var cymbal = pad.Instrument.Group() is InstrumentGroup.HiHat or InstrumentGroup.Crashes or InstrumentGroup.Ride;
        var zone = pad.Zone switch
        {
            Zone.Rim => Strings.MidiZoneRim,
            Zone.CrossStick => Strings.MidiZoneCrossStick,
            Zone.Bell => Strings.MidiZoneBell,
            Zone.Edge => Strings.MidiZoneEdge,
            _ when pad.Instrument is DrumInstrument.Kick or DrumInstrument.HiHatPedal || pad.Instrument.Group() is InstrumentGroup.Other => null,
            _ => cymbal ? Strings.MidiZoneBow : Strings.MidiZoneHead,
        };
        if (zone is not null)
            parts.Add(zone);
        if (pad.Articulation.HasFlag(Articulation.Open))
            parts.Add(Strings.MidiOpen);
        return string.Join(" · ", parts);
    }
}
