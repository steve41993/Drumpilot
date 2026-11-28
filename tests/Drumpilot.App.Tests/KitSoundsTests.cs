using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio;

namespace Drumpilot.App.Tests;

/// <summary>#200: the song's drums and the kit have their own sounds; one shared plug-in instance links the Drums and Kit volumes.</summary>
public sealed class KitSoundsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly FakeAudioOutput _output = new();

    public KitSoundsTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private const string Plugin = @"C:\Program Files\Common Files\VST3\Some Drummer.vst3";

    [Fact]
    public void Older_settings_keep_one_choice_for_both_and_the_same_plugin_is_shared_unless_two_instances_are_chosen()
    {
        var old = new DrumPlaybackSettings { KitEnabled = true, KitPath = Plugin };
        old.KitChoice().ShouldBe(Plugin); // no own sounds yet: the song's
        old.SamePlugin().ShouldBeTrue();
        old.SharesPlugin().ShouldBeTrue();
        (old with { KitOwnInstance = true }).SharesPlugin().ShouldBeFalse();
        (old with { KitEnabled = false }).SharesPlugin().ShouldBeFalse(); // nothing to share: the kit is not heard through Drumpilot
        (old with { KitOwnSounds = true, KitSoundsPath = Plugin.ToUpperInvariant() }).SamePlugin().ShouldBeTrue();
        (old with { KitOwnSounds = true, KitSoundsPath = null }).SamePlugin().ShouldBeFalse(); // the built-in kit for the hits
        new DrumPlaybackSettings { KitPath = "kit.sfz" }.SamePlugin().ShouldBeFalse();
        DrumPlaybackSettings.KitStateKey(Plugin).ShouldBe(Plugin + "#kit");
    }

    [Fact]
    public void With_one_shared_instance_the_drums_and_kit_volumes_move_together()
    {
        var audio = new AudioService(_output, _store);
        var card = new PlaybackSettingsViewModel(_store, audio) { KitVolume = 60, DrumsVolume = 80 };
        var mixer = new MixerViewModel(card, audio); // the Kit strip comes with the kit switched on
        card.KitEnabled = true;
        card.KitPath = Plugin; // shared: the Drums volume takes the Kit volume
        card.IsSamePlugin.ShouldBeTrue();
        card.DrumsVolume.ShouldBe(60);
        audio.VolumesLinked.ShouldBeTrue();

        card.KitVolume = 40;
        card.DrumsVolume.ShouldBe(40);
        card.DrumsVolume = 70;
        card.KitVolume.ShouldBe(70);
        _store.Load().DrumPlayback.KitVolume.ShouldBe(0.7f);

        var drums = mixer.Strips.First(s => s.Name == Resources.Strings.MixerDrums);
        var kit = mixer.Strips.First(s => s.Name == Resources.Strings.MixerKit);
        drums.Volume = 25;
        kit.Volume.ShouldBe(25);
        card.KitVolume.ShouldBe(25);

        card.KitOwnInstance = true; // two instances: independent again
        audio.VolumesLinked.ShouldBeFalse();
        card.DrumsVolume = 90;
        card.KitVolume.ShouldBe(25);
        kit.Volume.ShouldBe(25);
    }

    [Fact]
    public void The_kit_can_have_sounds_of_its_own()
    {
        var card = new PlaybackSettingsViewModel(_store, new AudioService(_output, _store)) { KitPath = Plugin };
        card.KitSoundsName.ShouldBe(Resources.Strings.KitSoundsSame);
        card.IsKitVst.ShouldBeTrue(); // the song's plug-in

        card.UseKitSounds(DrumPlaybackSettings.SoundFontSounds);
        card.KitSoundsName.ShouldBe(Resources.Strings.KitSoundFontSounds);
        card.IsKitVst.ShouldBeFalse();
        card.IsSamePlugin.ShouldBeFalse();
        _store.Load().DrumPlayback.KitChoice().ShouldBe(DrumPlaybackSettings.SoundFontSounds);
        _store.Load().DrumPlayback.KitPath.ShouldBe(Plugin); // the song's drums keep theirs

        card.UseSameKitSoundsCommand.Execute(null);
        _store.Load().DrumPlayback.KitChoice().ShouldBe(Plugin);
    }

    [Fact]
    public async Task A_kit_that_cannot_be_read_falls_back_for_its_own_role_only()
    {
        var broken = Path.Combine(_dir, "Broken.sfz");
        File.WriteAllText(broken, "<region> sample=missing.wav");
        // The song's drums: the SoundFont's synth; the kit: a sample kit that cannot be read.
        _store.Save(_store.Load() with
        {
            DrumPlayback = new DrumPlaybackSettings
            {
                KitEnabled = true, KitPath = DrumPlaybackSettings.SoundFontSounds, KitOwnSounds = true, KitSoundsPath = broken,
            },
        });
        var audio = new AudioService(_output, _store);
        await audio.StartKitAsync();
        await Eventually.True(() => audio.KitError is not null, "The kit's problem was not reported.");
        await Eventually.True(() => audio.KitReady, "The SoundFont's sounds did not take over for the kit.");
        _output.Engine!.Mixer.Channels.First(c => c.Name == "Drums").Source.ShouldBeOfType<DrumPlayback>(); // the song's drums untouched
    }
}
