using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio;

namespace Drumpilot.App.Tests;

public sealed class AudioSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeAudioOutput _output = new();

    public AudioSettingsTests() => _output.Drivers[FakeAudioOutput.Umc.Name] = FakeAudioOutput.Umc;

    public void Dispose() => TempDirectory.Delete(_dir);

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    private AudioSettingsViewModel Create() => new(Store, _output);

    [Fact]
    public async Task No_driver_is_opened_until_one_is_chosen()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.Drivers.ShouldBe(["UMC ASIO Driver"]);
        vm.SelectedDriver.ShouldBeNull();
        _output.Probed.ShouldBeEmpty();
        vm.HasError.ShouldBeFalse();
        vm.TestToneCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task Without_a_saved_output_the_Windows_default_is_chosen()
    {
        _output.Drivers[AudioOutputSettings.WindowsDefault] = new AsioDriverInfo(AudioOutputSettings.WindowsDefault, 2, 48000, [48000], [240, 480, 960, 1920], 480);
        var vm = Create();
        await vm.LoadAsync();
        vm.SelectedDriver.ShouldBe(AudioOutputSettings.WindowsDefault);
        vm.SampleRates.ShouldHaveSingleItem().Value.ShouldBe(48000);
        vm.TestToneCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task Without_drivers_a_hint_says_what_to_install()
    {
        _output.Drivers.Clear();
        var vm = Create();
        await vm.LoadAsync();
        vm.HasError.ShouldBeTrue();
        vm.Status.ShouldContain("ASIO4ALL");
    }

    [Fact]
    public async Task Choosing_a_driver_suggests_48_kHz_and_128_frames_and_saves_them()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.SelectedDriver = "UMC ASIO Driver";
        await vm.WhenIdleAsync();

        vm.SampleRates.Select(o => o.Label).ShouldBe(["44 100 Hz", "48 000 Hz", "96 000 Hz", "192 000 Hz"]);
        vm.SelectedSampleRate!.Value.ShouldBe(48000); // not the driver's current 192 kHz (spike #5)
        vm.SelectedBufferSize!.Label.ShouldBe($"128 smp ({2.7:0.0} ms)");
        vm.OutputChannels.Select(o => o.Label).ShouldBe(["Out 1 / 2", "Out 3 / 4"]);
        vm.Status.ShouldBe($"Reported output latency {3.7:0.0} ms"); // 128 + 48 samples at 48 kHz
        vm.TestToneCommand.CanExecute(null).ShouldBeTrue();
        Store.Load().Audio.ShouldBe(new AudioOutputSettings { Driver = "UMC ASIO Driver", SampleRate = 48000, BufferSize = 128, FirstChannel = 0 });
    }

    [Fact]
    public async Task The_saved_output_is_reopened_and_changes_are_saved()
    {
        Store.Save(new AppSettings { Audio = new() { Driver = "UMC ASIO Driver", SampleRate = 96000, BufferSize = 256, FirstChannel = 2 } });
        var vm = Create();
        await vm.LoadAsync();
        vm.SelectedSampleRate!.Value.ShouldBe(96000);
        vm.SelectedBufferSize!.Value.ShouldBe(256);
        vm.SelectedOutputChannels!.Label.ShouldBe("Out 3 / 4");

        vm.SelectedSampleRate = vm.SampleRates.Single(o => o.Value == 48000);
        await vm.WhenIdleAsync();
        vm.SelectedBufferSize!.Label.ShouldBe($"256 smp ({5.3:0.0} ms)"); // relabelled, same size
        Store.Load().Audio.SampleRate.ShouldBe(48000);
        _output.Checked[^1].ShouldBe(Store.Load().Audio);
    }

    [Fact]
    public async Task An_unplugged_interface_shows_the_driver_message()
    {
        _output.Unplugged.Add("Realtek ASIO");
        var vm = Create();
        await vm.LoadAsync();
        vm.SelectedDriver = "Realtek ASIO";
        await vm.WhenIdleAsync();
        vm.HasError.ShouldBeTrue();
        vm.Status.ShouldBe("Realtek ASIO could not be opened: No device is connected. Is the interface connected?");
        vm.TestToneCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task The_test_tone_plays_on_the_chosen_outputs()
    {
        var vm = Create();
        await vm.LoadAsync();
        vm.SelectedDriver = "UMC ASIO Driver";
        await vm.WhenIdleAsync();
        vm.SelectedOutputChannels = vm.OutputChannels[1];
        await vm.WhenIdleAsync();
        await vm.TestToneCommand.ExecuteAsync(null);
        _output.Tones.ShouldHaveSingleItem().FirstChannel.ShouldBe(2);
    }

    [Fact]
    public void The_settings_open_on_the_Audio_tab_and_all_tabs_are_there()
    {
        var settings = new SettingsPageViewModel(Store, _ => { }, _output, new FakeMidiInput(), new MemoryDeviceStore());
        settings.SelectedTab.ShouldBe(SettingsTab.Audio);
        settings.Tabs.ShouldAllBe(t => t.IsEnabled); // the last one, Practice, came with #31
        settings.Audio.IsLoaded.ShouldBeFalse(); // nothing is read before the page is shown
        settings.Shown();
        settings.Audio.IsLoaded.ShouldBeTrue();

        settings.SelectTabCommand.Execute(SettingsTab.Appearance);
        settings.IsAppearanceTab.ShouldBeTrue();
        settings.Tabs.Single(t => t.IsSelected).Tab.ShouldBe(SettingsTab.Appearance);
    }
}
