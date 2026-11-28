using Microsoft.Data.Sqlite;

namespace Drumpilot.Data.Tests;

/// <summary>#25: mapping profiles and the profile of each MIDI input.</summary>
public sealed class DeviceRepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, DrumpilotDb.FileName);

    public DeviceRepositoryTests() => DrumpilotDb.Migrate(DbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private DeviceRepository Repository => new(DbPath);

    [Fact]
    public void Profiles_are_added_replaced_and_listed_by_name()
    {
        var crimson = Repository.SaveMapping(null, "Crimson II", "{1}");
        Repository.SaveMapping(null, "Alesis Nitro", "{2}");
        Repository.SaveMapping(crimson, "Crimson II (custom)", "{3}").ShouldBe(crimson);
        Repository.ListMappings().Select(p => (p.Name, p.Json)).ShouldBe([("Alesis Nitro", "{2}"), ("Crimson II (custom)", "{3}")]);
    }

    [Fact]
    public void Each_input_remembers_its_profile_and_falls_back_to_gm_when_it_is_deleted()
    {
        var id = Repository.SaveMapping(null, "Crimson II", "{}");
        Repository.GetDeviceMapping("Alesis 3").ShouldBeNull(); // never seen = General MIDI
        Repository.SetDeviceMapping("Alesis 3", id);
        Repository.SetDeviceMapping("Alesis 1", null);
        Repository.GetDeviceMapping("Alesis 3").ShouldBe(id);
        Repository.DeleteMapping(id).ShouldBeTrue();
        Repository.GetDeviceMapping("Alesis 3").ShouldBeNull();
        Repository.ListMappings().ShouldBeEmpty();
    }
}
