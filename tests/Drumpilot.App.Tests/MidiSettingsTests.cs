using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

public sealed class MidiSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeMidiInput _input = new() { Ports = { "Alesis Crimson II", "Alesis 1", "Alesis 3" } };
    private readonly MemoryDeviceStore _mappings = new();

    public void Dispose() => TempDirectory.Delete(_dir);

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    private async Task<(MidiSettingsViewModel Vm, MidiService Service)> CreateAsync()
    {
        var service = new MidiService(_input, Store, _mappings);
        var vm = new MidiSettingsViewModel(service, action => action());
        await vm.LoadAsync();
        return (vm, service);
    }

    [Fact]
    public async Task No_port_is_opened_until_one_is_chosen()
    {
        var (vm, _) = await CreateAsync();
        vm.Ports.Select(p => p.Label).ShouldBe(["Alesis Crimson II", "Alesis 1", "Alesis 3"]);
        vm.SelectedPort.ShouldBeNull();
        _input.Opened.ShouldBeEmpty(); // WinMM ports are exclusive: never grab one unasked
        vm.IsConnected.ShouldBeFalse();
        vm.HasError.ShouldBeFalse();
    }

    [Fact]
    public async Task Disconnect_frees_the_input_until_connect()
    {
        // #120: WinMM inputs are exclusive; Disconnect lets another app take it, and nothing reopens it by itself.
        var (vm, service) = await CreateAsync();
        vm.SelectedPort = vm.Ports[2];
        vm.DisconnectCommand.Execute(null);
        _input.OpenPort.ShouldBeNull();
        vm.IsConnected.ShouldBeFalse();
        vm.Status.ShouldStartWith("Disconnected");

        await vm.RefreshCommand.ExecuteAsync(null);
        (await service.EnsureOpenAsync()).ShouldBeFalse(); // the play view does not take it back
        var (again, _) = await CreateAsync(); // nor does the next start
        _input.OpenPort.ShouldBeNull();
        again.SelectedPort!.Name.ShouldBe("Alesis 3");

        await again.ConnectCommand.ExecuteAsync(null);
        _input.OpenPort.ShouldBe("Alesis 3");
        again.IsConnected.ShouldBeTrue();
        Store.Load().Midi.Disconnected.ShouldBeFalse();
    }

    [Fact]
    public async Task Choosing_a_port_opens_and_remembers_it()
    {
        var (vm, _) = await CreateAsync();
        vm.SelectedPort = vm.Ports[2];
        _input.OpenPort.ShouldBe("Alesis 3");
        vm.IsConnected.ShouldBeTrue();
        vm.Ports[2].IsOpen.ShouldBeTrue();
        vm.Ports[0].IsOpen.ShouldBeFalse();
        Store.Load().Midi.Port.ShouldBe("Alesis 3");

        _input.Close();
        var (again, _) = await CreateAsync();
        again.SelectedPort!.Name.ShouldBe("Alesis 3");
        _input.OpenPort.ShouldBe("Alesis 3");
    }

    [Fact]
    public async Task A_busy_port_says_which_app_problem_it_is()
    {
        _input.Busy.Add("Alesis Crimson II");
        var (vm, _) = await CreateAsync();
        vm.SelectedPort = vm.Ports[0];
        vm.HasError.ShouldBeTrue();
        vm.Status.ShouldContain("in use by another app");
        vm.IsConnected.ShouldBeFalse();
        Store.Load().Midi.Port.ShouldBe("Alesis Crimson II"); // the choice is kept for a later retry
    }

    [Fact]
    public async Task A_disconnected_saved_port_stays_listed_and_reconnects_on_refresh()
    {
        Store.Save(new AppSettings { Midi = new MidiInputSettings { Port = "Alesis 3" } });
        _input.Ports.Remove("Alesis 3");
        var (vm, _) = await CreateAsync();
        vm.SelectedPort!.Label.ShouldBe("Alesis 3 (not connected)");
        vm.HasError.ShouldBeTrue();
        vm.Status.ShouldContain("not connected");

        _input.Ports.Add("Alesis 3");
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedPort!.IsMissing.ShouldBeFalse();
        vm.IsConnected.ShouldBeTrue();
        vm.HasError.ShouldBeFalse();
    }

    [Fact]
    public async Task Monitor_shows_notes_with_their_pad_newest_first()
    {
        var (vm, service) = await CreateAsync();
        vm.SelectedPort = vm.Ports[2];
        _input.Send(MidiMessage.NoteOnMessage(38, 96, System.Diagnostics.Stopwatch.GetTimestamp()));
        _input.Send(MidiMessage.NoteOnMessage(61, 90, 0));
        vm.Monitor.Count.ShouldBe(2);
        vm.Monitor[0].Message.ShouldBe("note 61 vel 90");
        vm.Monitor[0].TargetText.ShouldBe("→ unmapped");
        vm.Monitor[0].IsUnmapped.ShouldBeTrue();
        vm.Monitor[1].TargetText.ShouldBe("→ Snare · head");
        vm.Monitor[1].Time.ShouldMatch(@"^\d\d:\d\d:\d\d\.\d\d\d$");
    }

    [Fact]
    public async Task Monitor_leaves_out_clock_and_note_offs_and_merges_a_moving_pedal()
    {
        var (vm, _) = await CreateAsync();
        _input.Send(new MidiMessage(0, 0xF8, 0, 0)); // clock
        _input.Send(new MidiMessage(0, 0x99, 38, 0)); // note off as velocity 0
        _input.Send(new MidiMessage(0, 0xB9, 4, 100));
        _input.Send(new MidiMessage(0, 0xB9, 4, 112));
        _input.Send(new MidiMessage(0, 0xA9, 49, 127)); // choke
        vm.Monitor.Select(e => e.Message + " " + e.TargetText).ShouldBe(["aftertouch 49 val 127 → Crash · choke", "CC 4 val 112 → hi-hat pedal"]);
    }

    [Fact]
    public async Task Monitor_keeps_the_latest_entries()
    {
        var (vm, _) = await CreateAsync();
        for (var i = 0; i < MidiSettingsViewModel.MonitorCapacity + 5; i++)
            _input.Send(MidiMessage.NoteOnMessage(36, 1 + i % 127, i));
        vm.Monitor.Count.ShouldBe(MidiSettingsViewModel.MonitorCapacity);
        vm.ClearMonitorCommand.Execute(null);
        vm.Monitor.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(DrumInstrument.Kick, Zone.Default, Articulation.None, "Kick")]
    [InlineData(DrumInstrument.HiHat, Zone.Default, Articulation.Open, "Hi-hat · bow · open")]
    [InlineData(DrumInstrument.Ride, Zone.Bell, Articulation.None, "Ride · bell")]
    [InlineData(DrumInstrument.Tom1, Zone.Default, Articulation.None, "Tom 1 · head")]
    [InlineData(DrumInstrument.Cowbell, Zone.Default, Articulation.None, "Cowbell")]
    public void Pad_text(DrumInstrument instrument, Zone zone, Articulation articulation, string text) =>
        MidiSettingsViewModel.PadText(new MappedPad(instrument, zone, articulation)).ShouldBe(text);

    [Fact]
    public async Task Injected_messages_reach_the_monitor()
    {
        var (vm, service) = await CreateAsync();
        service.Inject(MidiMessage.NoteOnMessage(36, 103, 0));
        vm.Monitor.ShouldHaveSingleItem().TargetText.ShouldBe("→ Kick");
    }
}
