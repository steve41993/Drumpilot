using System.Diagnostics;
using Drumpilot.Data;
using Drumpilot.Midi;

namespace Drumpilot.App.Services;

/// <summary>
/// The drum module's MIDI input (#24): opens the chosen port, remembers it and passes every message on with its QPC arrival time,
/// read through the input's mapping profile (#25). Shared by the settings (hit monitor, mapping) and, later, judging and step input.
/// A port is only opened once the user chose it, because WinMM ports are exclusive (other apps lose that port while Drumpilot holds it).
/// </summary>
public sealed class MidiService : IDisposable
{
    private readonly IMidiInput _input;
    private readonly SettingsStore _store;
    private readonly BusyDeviceStore _mappings;
    private readonly long _anchorTimestamp = Stopwatch.GetTimestamp();
    private readonly DateTime _anchorTime = DateTime.Now;

    public MidiService(IMidiInput input, SettingsStore store, IDeviceStore mappings)
    {
        _input = input;
        _store = store;
        _mappings = new BusyDeviceStore(mappings);
        input.MessageReceived += Forward;
    }

    /// <summary>Every message, on the driver's thread (or the caller's for <see cref="Inject"/>).</summary>
    public event Action<MidiMessage>? MessageReceived;

    /// <summary>Every message read through the profile (hits, chokes, pedal), on the same thread as <see cref="MessageReceived"/>.</summary>
    public event Action<KitEvent>? KitEventReceived;

    /// <summary>The profile changed (other profile chosen, edited, imported); on the UI thread.</summary>
    public event Action? ProfileChanged;

    public KitInput Kit { get; } = new(MappingProfile.GeneralMidi);

    /// <summary>The current input's mapping profile.</summary>
    public MappingProfile Profile => Kit.Profile;

    /// <summary>Estimated delay from a pad hit to its MIDI message (module scan + USB) when nothing better is known (#28).</summary>
    public const double DefaultInputLatencyMs = 3;

    /// <summary>The current input's latency settings (#28).</summary>
    public DeviceLatency Latency { get; private set; } = new(null, 0);

    /// <summary>The input latency used: the input's own value or the default estimate.</summary>
    public double InputLatencyMs => Latency.InputLatencyMs ?? DefaultInputLatencyMs;

    /// <summary>Saves the current input's latency settings.</summary>
    public async Task SaveLatencyAsync(DeviceLatency latency)
    {
        Latency = latency;
        await _mappings.SetLatencyAsync(DeviceKey, latency);
    }

    /// <summary>The database id of <see cref="Profile"/>; null = the built-in General MIDI profile.</summary>
    public int? ProfileId { get; private set; }

    /// <summary>Profile reads or writes are in flight (the dev bridge waits for them).</summary>
    public bool IsBusy => _mappings.IsBusy;

    public string? OpenPort => _input.OpenPort;

    public string? SavedPort => _store.Load().Midi.Port;

    /// <summary>The input whose profile is shown and edited: the open one, else the saved one ("" before any was chosen).</summary>
    public string DeviceKey => OpenPort ?? SavedPort ?? "";

    public IReadOnlyList<string> GetPortNames() => _input.GetPortNames();

    /// <summary>Remembers <paramref name="port"/>, opens it and loads its mapping profile.</summary>
    /// <exception cref="MidiInputException">Not connected, in use by another app, or failed (the choice is still saved).</exception>
    public async Task OpenAsync(string port)
    {
        _store.Save(_store.Load() with { Midi = new MidiInputSettings { Port = port } }); // also ends a Disconnect (#120)
        try
        {
            _input.Open(port);
        }
        finally
        {
            await LoadDeviceProfileAsync();
        }
    }

    /// <summary>The user disconnected the input (#120); nothing opens it by itself until it is connected again.</summary>
    public bool IsDisconnected => _store.Load().Midi.Disconnected;

    /// <summary>Closes the input and keeps it closed, so other apps can use it (#120); <see cref="OpenAsync"/> connects again.</summary>
    public void Disconnect()
    {
        _input.Close();
        _store.Save(_store.Load() with { Midi = _store.Load().Midi with { Disconnected = true } });
    }

    /// <summary>Opens the saved input if none is open (the play view and the latency test need the kit); false if there is none, it
    /// fails, or the user disconnected it (#120).</summary>
    public async Task<bool> EnsureOpenAsync()
    {
        if (OpenPort is not null)
            return true;
        if (IsDisconnected || SavedPort is not { } saved)
            return false;
        try
        {
            await OpenAsync(saved);
        }
        catch (MidiInputException)
        {
            // the caller shows that the kit is missing
        }
        return OpenPort is not null;
    }

    /// <summary>Loads the profile assigned to <see cref="DeviceKey"/> (General MIDI if none or if it is gone).</summary>
    public async Task LoadDeviceProfileAsync()
    {
        Latency = await _mappings.GetLatencyAsync(DeviceKey);
        var id = await _mappings.GetDeviceAsync(DeviceKey);
        var stored = id is { } i ? (await _mappings.ListAsync()).FirstOrDefault(p => p.Id == i) : null;
        SetProfile(stored?.Id, stored?.Profile ?? MappingProfile.GeneralMidi);
    }

    public Task<IReadOnlyList<StoredProfile>> ListProfilesAsync() => _mappings.ListAsync();

    /// <summary>Switches the current input to a stored profile (null = General MIDI).</summary>
    public async Task UseProfileAsync(int? id)
    {
        await _mappings.SetDeviceAsync(DeviceKey, id);
        await LoadDeviceProfileAsync();
    }

    /// <summary>Saves <paramref name="profile"/>: replaces the current stored profile, or (<paramref name="asNew"/>, or while General MIDI is
    /// current) stores it as a new one for this input.</summary>
    public async Task SaveProfileAsync(MappingProfile profile, bool asNew = false)
    {
        var id = await _mappings.SaveAsync(asNew ? null : ProfileId, profile);
        if (id != ProfileId)
            await _mappings.SetDeviceAsync(DeviceKey, id);
        SetProfile(id, profile);
    }

    /// <summary>Deletes a stored profile; inputs that used it fall back to General MIDI.</summary>
    public async Task DeleteProfileAsync(int id)
    {
        await _mappings.DeleteAsync(id);
        await LoadDeviceProfileAsync();
    }

    /// <summary>A message as if it came from the kit (dev tools #91, tests).</summary>
    public void Inject(MidiMessage message) => Forward(message);

    /// <summary>The wall-clock time of a QPC timestamp, for display.</summary>
    public DateTime LocalTime(long timestamp) =>
        _anchorTime + TimeSpan.FromSeconds((double)(timestamp - _anchorTimestamp) / Stopwatch.Frequency);

    private void SetProfile(int? id, MappingProfile profile)
    {
        ProfileId = id;
        Kit.Profile = profile;
        ProfileChanged?.Invoke();
    }

    private void Forward(MidiMessage message)
    {
        MessageReceived?.Invoke(message);
        if (Kit.Read(message) is { } kitEvent)
            KitEventReceived?.Invoke(kitEvent);
    }

    public void Dispose() => _input.Dispose();
}

/// <summary>Counts the store calls in flight.</summary>
internal sealed class BusyDeviceStore(IDeviceStore inner) : IDeviceStore
{
    private int _busy;

    public bool IsBusy => Volatile.Read(ref _busy) > 0;

    public Task<IReadOnlyList<StoredProfile>> ListAsync() => Track(inner.ListAsync());
    public Task<int> SaveAsync(int? id, MappingProfile profile) => Track(inner.SaveAsync(id, profile));
    public Task DeleteAsync(int id) => Track(Done(inner.DeleteAsync(id)));
    public Task<int?> GetDeviceAsync(string port) => Track(inner.GetDeviceAsync(port));
    public Task SetDeviceAsync(string port, int? profileId) => Track(Done(inner.SetDeviceAsync(port, profileId)));
    public Task<DeviceLatency> GetLatencyAsync(string port) => Track(inner.GetLatencyAsync(port));
    public Task SetLatencyAsync(string port, DeviceLatency latency) => Track(Done(inner.SetLatencyAsync(port, latency)));

    private static async Task<bool> Done(Task task)
    {
        await task;
        return true;
    }

    private async Task<T> Track<T>(Task<T> task)
    {
        Interlocked.Increment(ref _busy);
        try
        {
            return await task;
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
        }
    }
}
