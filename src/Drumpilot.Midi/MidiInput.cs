using System.Diagnostics;
using System.Runtime.Versioning;
using NAudio;
using NAudio.Midi;

namespace Drumpilot.Midi;

/// <summary>The chosen MIDI input (#24). Saved in the app settings; mapping profiles per device follow with #25.</summary>
public sealed record MidiInputSettings
{
    /// <summary>The input port's name, e.g. the splitter's virtual port "Alesis 3". Nothing is opened until the user chose one.</summary>
    public string? Port { get; init; }

    /// <summary>The user disconnected the input (#120): it stays closed (free for other apps) until Connect.</summary>
    public bool Disconnected { get; init; }
}

public enum MidiInputError
{
    /// <summary>The port is not there (device unplugged, splitter not running).</summary>
    NotFound,

    /// <summary>Another app holds the port; WinMM inputs are exclusive.</summary>
    InUse,
    Failed,
}

public sealed class MidiInputException(MidiInputError error, string port, string detail, Exception? inner = null)
    : Exception($"{port}: {detail}", inner)
{
    public MidiInputError Error { get; } = error;
    public string Port { get; } = port;
    public string Detail { get; } = detail;
}

/// <summary>A MIDI input port. WinMM today; WinRT or Windows MIDI Services can be added behind it (spike #6).</summary>
public interface IMidiInput : IDisposable
{
    IReadOnlyList<string> GetPortNames();

    /// <summary>The open port, or null.</summary>
    string? OpenPort { get; }

    /// <summary>Opens <paramref name="port"/> (closing the current one) and starts receiving.</summary>
    /// <exception cref="MidiInputException">Not found, in use by another app, or failed.</exception>
    void Open(string port);

    void Close();

    /// <summary>Raised on the driver's thread for every short message, stamped with QPC on arrival. Keep handlers short.</summary>
    event Action<MidiMessage>? MessageReceived;
}

/// <summary>WinMM input via NAudio (spike #6). Ports are exclusive: while it is open, no other app receives that port.</summary>
[SupportedOSPlatform("windows")]
public sealed class WinMmMidiInput : IMidiInput
{
    private MidiIn? _input;

    public string? OpenPort { get; private set; }

    public event Action<MidiMessage>? MessageReceived;

    public IReadOnlyList<string> GetPortNames() =>
        Enumerable.Range(0, MidiIn.NumberOfDevices).Select(i => MidiIn.DeviceInfo(i).ProductName).ToList();

    public void Open(string port)
    {
        Close();
        var index = GetPortNames().ToList().IndexOf(port);
        if (index < 0)
            throw new MidiInputException(MidiInputError.NotFound, port, "not connected");
        MidiIn input;
        try
        {
            input = new MidiIn(index);
        }
        catch (MmException e)
        {
            var error = e.Result is MmResult.AlreadyAllocated or MmResult.HandleBusy ? MidiInputError.InUse
                : e.Result is MmResult.BadDeviceId ? MidiInputError.NotFound
                : MidiInputError.Failed;
            throw new MidiInputException(error, port, e.Result.ToString(), e);
        }
        input.MessageReceived += (_, e) => MessageReceived?.Invoke(MidiMessage.FromRaw(e.RawMessage, Stopwatch.GetTimestamp()));
        input.Start();
        _input = input;
        OpenPort = port;
    }

    public void Close()
    {
        if (_input is null)
            return;
        try
        {
            _input.Stop();
        }
        catch (MmException)
        {
            // An unplugged device can no longer be stopped; closing frees the handle anyway.
        }
        _input.Dispose();
        _input = null;
        OpenPort = null;
    }

    public void Dispose() => Close();
}
