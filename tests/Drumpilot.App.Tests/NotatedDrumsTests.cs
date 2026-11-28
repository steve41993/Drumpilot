using Drumpilot.App.Services;
using Drumpilot.Audio;

namespace Drumpilot.App.Tests;

/// <summary>#209: the notated drums are off where you practise (you play them), and play in the editor and the previews.</summary>
public sealed class NotatedDrumsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    public void They_are_off_by_default_and_a_setup_from_before_is_switched_once()
    {
        new DrumPlaybackSettings().Enabled.ShouldBeFalse();

        var before = new AppSettings { DrumPlayback = new DrumPlaybackSettings { Enabled = true, KitEnabled = true } };
        var switched = before.WithNotatedDrumsOffOnce();
        (switched.DrumPlayback.Enabled, switched.DrumPlayback.KitEnabled, switched.NotatedDrumsOffOnce).ShouldBe((false, true, true)); // the kit stays
        var choice = switched with { DrumPlayback = switched.DrumPlayback with { Enabled = true } }; // switched on again by the player
        choice.WithNotatedDrumsOffOnce().ShouldBeSameAs(choice); // only once
    }

    [Fact]
    public async Task Where_you_practise_they_follow_the_setting_elsewhere_they_play()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var audio = new AudioService(new FakeAudioOutput(), store);
        (await audio.EnsureEngineAsync()).ShouldNotBeNull(); // the engine with its Drums channel
        var drums = () => audio.Engine!.Mixer.Channels.Single(c => c.Name == "Drums").Muted;

        audio.IsPracticing.ShouldBeFalse(); // the editor, the previews
        (audio.DrumsMuted, drums()).ShouldBe((false, false));

        audio.IsPracticing = true; // the play view: the setting, off by default
        (audio.DrumsMuted, drums()).ShouldBe((true, true));
        store.Save(store.Load() with { DrumPlayback = store.Load().DrumPlayback with { Enabled = true } });
        audio.DrumPlaybackSettingsChanged(store.Load().DrumPlayback);
        (audio.DrumsMuted, drums()).ShouldBe((false, false));

        audio.IsPracticing = false;
        audio.OtherDrumsMuted = true; // the editor's own mute
        (audio.DrumsMuted, drums()).ShouldBe((true, true));
    }
}
