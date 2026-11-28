using Drumpilot.Data;
using Drumpilot.Midi;

namespace Drumpilot.App.Services;

/// <summary>A user's mapping profile with its database id.</summary>
public sealed record StoredProfile(int Id, MappingProfile Profile);

/// <summary>Where mapping profiles (#25) and the settings of each MIDI input (its profile, latency #28) are kept; tests use an in-memory store.</summary>
public interface IDeviceStore
{
    Task<IReadOnlyList<StoredProfile>> ListAsync();

    /// <summary>Adds (<paramref name="id"/> null) or replaces a profile; returns its id.</summary>
    Task<int> SaveAsync(int? id, MappingProfile profile);

    Task DeleteAsync(int id);

    /// <summary>The input's profile id; null = General MIDI.</summary>
    Task<int?> GetDeviceAsync(string port);

    Task SetDeviceAsync(string port, int? profileId);

    /// <summary>The input's latency settings (defaults for an input never seen).</summary>
    Task<DeviceLatency> GetLatencyAsync(string port);

    Task SetLatencyAsync(string port, DeviceLatency latency);
}

/// <summary>Mapping profiles and input settings in the SQLite database, on a background thread once the database is migrated.</summary>
public sealed class DbDeviceStore(string databasePath, Task ready) : IDeviceStore
{
    private readonly DeviceRepository _repository = new(databasePath);

    public Task<IReadOnlyList<StoredProfile>> ListAsync() => Run(() => (IReadOnlyList<StoredProfile>)_repository.ListMappings()
        .Select(Parse).OfType<StoredProfile>().ToList());

    public Task<int> SaveAsync(int? id, MappingProfile profile) =>
        Run(() => _repository.SaveMapping(id, profile.Name, MappingProfileJson.ToJson(profile)));

    public Task DeleteAsync(int id) => Run(() => _repository.DeleteMapping(id));

    public Task<int?> GetDeviceAsync(string port) => Run(() => _repository.GetDeviceMapping(port));

    public Task SetDeviceAsync(string port, int? profileId) => Run(() =>
    {
        _repository.SetDeviceMapping(port, profileId);
        return true;
    });

    public Task<DeviceLatency> GetLatencyAsync(string port) => Run(() => _repository.GetDeviceLatency(port));

    public Task SetLatencyAsync(string port, DeviceLatency latency) => Run(() =>
    {
        _repository.SetDeviceLatency(port, latency);
        return true;
    });

    // A profile written by a newer Drumpilot is left out rather than breaking the list.
    private static StoredProfile? Parse(StoredMappingProfile stored)
    {
        try
        {
            return new StoredProfile(stored.Id, MappingProfileJson.FromJson(stored.Json));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task<T> Run<T>(Func<T> work)
    {
        await ready;
        return await Task.Run(work);
    }
}
