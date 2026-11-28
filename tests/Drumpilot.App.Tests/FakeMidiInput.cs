using Drumpilot.App.Services;
using Drumpilot.Data;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>MIDI input with configurable ports; <see cref="Send"/> plays a message as if the kit sent it.</summary>
internal sealed class FakeMidiInput : IMidiInput
{
    public List<string> Ports { get; } = [];

    /// <summary>Ports another app holds.</summary>
    public HashSet<string> Busy { get; } = [];

    public List<string> Opened { get; } = [];

    public string? OpenPort { get; private set; }

    public event Action<MidiMessage>? MessageReceived;

    public IReadOnlyList<string> GetPortNames() => Ports.ToList();

    public void Open(string port)
    {
        Close();
        if (!Ports.Contains(port))
            throw new MidiInputException(MidiInputError.NotFound, port, "not connected");
        if (Busy.Contains(port))
            throw new MidiInputException(MidiInputError.InUse, port, "AlreadyAllocated");
        Opened.Add(port);
        OpenPort = port;
    }

    public void Close() => OpenPort = null;

    public void Send(MidiMessage message) => MessageReceived?.Invoke(message);

    public void Dispose() => Close();
}

/// <summary>Mapping profiles in memory; every call completes at once.</summary>
internal sealed class MemoryDeviceStore : IDeviceStore
{
    private readonly Dictionary<int, MappingProfile> _profiles = [];
    private readonly Dictionary<string, int?> _devices = [];
    private readonly Dictionary<string, DeviceLatency> _latencies = [];
    private int _next = 1;

    public IReadOnlyDictionary<string, int?> Devices => _devices;

    public Task<IReadOnlyList<StoredProfile>> ListAsync() =>
        Task.FromResult<IReadOnlyList<StoredProfile>>(_profiles.OrderBy(p => p.Value.Name).Select(p => new StoredProfile(p.Key, p.Value)).ToList());

    public Task<int> SaveAsync(int? id, MappingProfile profile)
    {
        var key = id ?? _next++;
        _profiles[key] = profile;
        return Task.FromResult(key);
    }

    public Task DeleteAsync(int id)
    {
        _profiles.Remove(id);
        foreach (var device in _devices.Where(d => d.Value == id).ToList())
            _devices[device.Key] = null;
        return Task.CompletedTask;
    }

    public Task<int?> GetDeviceAsync(string port) => Task.FromResult(_devices.GetValueOrDefault(port));

    public Task<DeviceLatency> GetLatencyAsync(string port) => Task.FromResult(_latencies.GetValueOrDefault(port) ?? new DeviceLatency(null, 0));

    public Task SetLatencyAsync(string port, DeviceLatency latency)
    {
        _latencies[port] = latency;
        return Task.CompletedTask;
    }

    public Task SetDeviceAsync(string port, int? profileId)
    {
        _devices[port] = profileId;
        return Task.CompletedTask;
    }
}
