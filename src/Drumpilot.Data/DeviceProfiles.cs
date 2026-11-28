using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>A user's mapping profile (table <c>MappingProfiles</c>, #25); the profile itself is versioned JSON written by Drumpilot.Midi.</summary>
public sealed class MappingProfileItem
{
    public int Id { get; set; }
    public int ProfileId { get; set; } = 1;
    public required string Name { get; set; }
    public required string Json { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Settings of one MIDI input (table <c>DeviceProfiles</c>): its mapping profile, later the latency offset (#28).</summary>
public sealed class DeviceProfile
{
    public int Id { get; set; }
    public int ProfileId { get; set; } = 1;

    /// <summary>The MIDI input port's name, e.g. "Alesis 3".</summary>
    public required string PortName { get; set; }

    /// <summary>The mapping profile; null = the built-in General MIDI profile.</summary>
    public int? MappingProfileId { get; set; }

    /// <summary>Delay from hitting a pad to the message arriving (module + USB), ms; null = the default estimate (#28).</summary>
    public double? InputLatencyMs { get; set; }

    /// <summary>Manual shift of all hits, ms (negative = earlier); the player decides it (#28).</summary>
    public double FineTuneMs { get; set; }
}

/// <summary>Latency settings of one MIDI input (#28).</summary>
public sealed record DeviceLatency(double? InputLatencyMs, double FineTuneMs);

/// <summary>One stored mapping profile.</summary>
public sealed record StoredMappingProfile(int Id, string Name, string Json);

/// <summary>Mapping profiles and which one each MIDI input uses (#25). Each call opens its own short-lived context.</summary>
public sealed class DeviceRepository(string databasePath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public IReadOnlyList<StoredMappingProfile> ListMappings()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.MappingProfiles.AsNoTracking().OrderBy(p => p.Name).Select(p => new StoredMappingProfile(p.Id, p.Name, p.Json)).ToList();
    }

    /// <summary>Adds a profile (<paramref name="id"/> null) or replaces one; returns its id.</summary>
    public int SaveMapping(int? id, string name, string json)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var item = id is { } existing ? db.MappingProfiles.Find(existing) : null;
        if (item is null)
        {
            item = new MappingProfileItem { Name = name, Json = json };
            db.MappingProfiles.Add(item);
        }
        item.Name = name;
        item.Json = json;
        item.UpdatedAt = _clock.GetUtcNow();
        db.SaveChanges();
        return item.Id;
    }

    /// <summary>Deletes a profile; inputs that used it fall back to General MIDI.</summary>
    public bool DeleteMapping(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        db.DeviceProfiles.Where(d => d.MappingProfileId == id).ExecuteUpdate(s => s.SetProperty(d => d.MappingProfileId, (int?)null));
        return db.MappingProfiles.Where(p => p.Id == id).ExecuteDelete() > 0;
    }

    /// <summary>The mapping profile of an input; null = General MIDI (also for inputs never seen).</summary>
    public int? GetDeviceMapping(string port)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.DeviceProfiles.AsNoTracking().Where(d => d.PortName == port).Select(d => d.MappingProfileId).FirstOrDefault();
    }

    public void SetDeviceMapping(string port, int? mappingId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var device = db.DeviceProfiles.FirstOrDefault(d => d.PortName == port);
        if (device is null)
            db.DeviceProfiles.Add(device = new DeviceProfile { PortName = port });
        device.MappingProfileId = mappingId;
        db.SaveChanges();
    }

    /// <summary>The latency settings of an input (defaults for inputs never seen).</summary>
    public DeviceLatency GetDeviceLatency(string port)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.DeviceProfiles.AsNoTracking().Where(d => d.PortName == port).Select(d => new DeviceLatency(d.InputLatencyMs, d.FineTuneMs))
            .FirstOrDefault() ?? new DeviceLatency(null, 0);
    }

    public void SetDeviceLatency(string port, DeviceLatency latency)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var device = db.DeviceProfiles.FirstOrDefault(d => d.PortName == port);
        if (device is null)
            db.DeviceProfiles.Add(device = new DeviceProfile { PortName = port });
        device.InputLatencyMs = latency.InputLatencyMs;
        device.FineTuneMs = latency.FineTuneMs;
        db.SaveChanges();
    }
}
