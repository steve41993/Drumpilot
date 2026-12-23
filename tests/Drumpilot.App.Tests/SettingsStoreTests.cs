using Drumpilot.App.Services;

namespace Drumpilot.App.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Missing_file_gives_defaults() =>
        new SettingsStore(FilePath).Load().ShouldBe(new AppSettings());

    [Fact]
    public void Saved_settings_are_loaded_again()
    {
        var store = new SettingsStore(FilePath);
        var settings = new AppSettings { Theme = AppTheme.Dark, MainWindow = new WindowPlacement(-1800, 40, 1400, 900, Maximized: true) };
        store.Save(settings);
        store.Load().ShouldBe(settings);
    }

    [Fact]
    public void Saves_at_the_same_time_do_not_get_in_each_others_way()
    {
        // #182: two settings changed at once shared the temporary file and one move failed ("access denied").
        var stores = Enumerable.Range(0, 4).Select(_ => new SettingsStore(FilePath)).ToList();
        Parallel.For(0, 200, i => stores[i % stores.Count].Save(new AppSettings { AutoAlignToleranceMs = 5 + i % 90 }));
        new SettingsStore(FilePath).Load().AutoAlignToleranceMs.ShouldBeInRange(5, 94); // one of them, whole
        Directory.GetFiles(_dir, "*.tmp").ShouldBeEmpty();
    }

    [Fact]
    public void Corrupt_file_gives_defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ not json");
        new SettingsStore(FilePath).Load().ShouldBe(new AppSettings());
        File.ReadAllText(FilePath + SettingsStore.DamagedSuffix).ShouldBe("{ not json"); // #235: kept, the next save replaces it
    }

    [Fact]
    public async Task A_file_held_for_a_moment_does_not_lose_the_settings()
    {
        // #235: a read that failed gave the defaults, and the next save wrote them over everything.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """{ "theme": "dark" }""");
        Task<AppSettings> load;
        await using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            load = Task.Run(() => new SettingsStore(FilePath).Load());
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        (await load).Theme.ShouldBe(AppTheme.Dark);
    }

    [Fact]
    public void Reads_come_from_memory_until_the_file_changes()
    {
        // #206: the file holds the plug-ins' states (hundreds of KB); parsing it at every read made garbage that pauses the audio.
        var store = new SettingsStore(FilePath);
        store.Save(new AppSettings { Theme = AppTheme.Dark, KitVoices = "crash2" });
        var first = store.Load();
        first.Theme.ShouldBe(AppTheme.Dark);
        store.Load().ShouldBeSameAs(first); // not read again
        new SettingsStore(FilePath).Load().ShouldBeSameAs(first); // another store of the same file shares it

        // Changed from outside (another process): read again.
        File.WriteAllText(FilePath, """{ "theme": "light", "kitVoices": "crash2 china" }""");
        File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow.AddSeconds(5));
        var changed = store.Load();
        (changed.Theme, changed.KitVoices).ShouldBe((AppTheme.Light, "crash2 china"));
        store.Load().ShouldBeSameAs(changed);
    }

    [Fact]
    public void File_is_readable_json_with_enum_names()
    {
        new SettingsStore(FilePath).Save(new AppSettings { Theme = AppTheme.Light });
        File.ReadAllText(FilePath).ShouldContain("\"theme\": \"light\"");
    }
}
