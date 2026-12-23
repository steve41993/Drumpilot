using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Tests;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly List<AppTheme> _appliedThemes = [];

    public void Dispose()
    {
        TempDirectory.Delete(_dir);
    }

    private SettingsStore Store => new(Path.Combine(_dir, "settings.json"));

    private MainWindowViewModel Create() => new(new SettingsPageViewModel(Store, _appliedThemes.Add, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()), new CommandRegistry(), TestLibrary.Create(_dir));

    [Fact]
    public void About_sits_at_the_bottom_of_the_sidebar_and_settings_stay_reachable()
    {
        // #172, #171: About and Help are docked below Settings; opening the settings (Ctrl+,) no longer assumes Settings is the last item.
        var vm = Create();
        vm.Items.Where(i => i.Dock == Avalonia.Controls.Dock.Bottom).Select(i => i.Page).ShouldBe([vm.About, vm.Help]); // About lowest
        vm.NavigateToSettings();
        vm.CurrentPage.ShouldBe(vm.Settings);
        vm.Navigate(vm.Items.IndexOf(vm.Items.First(i => i.Page == vm.About)) + 1);
        vm.CurrentPage.ShouldBe(vm.About);
    }

    [Fact]
    public void F1_opens_the_help_topic_of_the_view_and_the_shortcuts_moved_to_shift_F1()
    {
        // #171: F1 is the help of the view (in the browser), Shift+F1 and ? the keyboard shortcuts.
        var commands = new CommandRegistry();
        var vm = new MainWindowViewModel(new SettingsPageViewModel(Store, _appliedThemes.Add, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()),
            commands, TestLibrary.Create(_dir));
        var opened = new List<string>();
        vm.OpenHelp = opened.Add;
        commands.Commands.Single(c => c.Id == "app.help").GestureText.ShouldBe("F1");
        commands.Commands.Single(c => c.Id == "app.cheatSheet").GestureText.ShouldBe("Shift+F1");

        vm.OpenHelpForCurrentView();
        vm.Navigate(3);
        vm.OpenHelpForCurrentView();
        vm.NavigateToSettings();
        vm.Settings.SelectedTab = SettingsTab.Practice;
        vm.OpenHelpForCurrentView();
        opened.ShouldBe(["library", "editor", "judging"]);
    }

    [Fact]
    public void The_help_is_built_into_the_app_and_its_search_reads_the_topics_text()
    {
        // #171: docs/help/*.md as pages under Help (tools/HelpBuilder at build time); the Help page searches their text.
        HelpTopics.All.Select(t => t.Id).ShouldContain("play");
        HelpTopics.All[0].Id.ShouldBe(HelpTopics.Index);
        File.Exists(Path.Combine(HelpTopics.Folder, "play.html")).ShouldBeTrue();
        var opened = new List<string>();
        var help = new HelpPageViewModel(HelpTopics.All, opened.Add) { Search = "tempo trainer" };
        help.Topics.Select(t => t.Id).ShouldContain("play"); // in the text, not the title
        help.Topics.ShouldNotContain(t => t.Id == "sounds");
        help.OpenTopicCommand.Execute(help.Topics[0]);
        opened.ShouldBe([help.Topics[0].Id]);
        new HelpPageViewModel(HelpTopics.All, opened.Add) { Search = "xylophone" }.NothingFound.ShouldBeTrue();
    }

    [Fact]
    public void The_version_comes_with_its_commit_and_the_report_says_what_runs()
    {
        AppInfo.Version.ShouldMatch(@"^\d+\.\d+\.\d+(\.\d+)?$"); // a point milestone adds a fourth part (0.1.14.1)
        AppInfo.FullVersion.ShouldStartWith(AppInfo.Version);
        var report = AppInfo.Report("ASIO: UMC", "Alesis 3").Split(Environment.NewLine);
        report[0].ShouldStartWith($"Drumpilot {AppInfo.VersionText}");
        // #202: the build id is the commit's short hash.
        AppInfo.BuildIdOf("0.1.14+19a02dea0ed3abb7a2949ffe8568aa37f6cfb936").ShouldBe("19a02de");
        AppInfo.BuildIdOf("0.1.14").ShouldBe("");
        AppInfo.VersionTextOf("0.1.14", "19a02de").ShouldBe("0.1.14 · Build 19a02de");
        AppInfo.VersionTextOf("0.1.14", "").ShouldBe("0.1.14");
        AppInfo.BuildId.ShouldMatch("^[0-9a-f]{7}$"); // this build comes from a commit
        report.ShouldContain("Audio: ASIO: UMC");
        report.ShouldContain("MIDI: Alesis 3");
    }

    [Fact]
    public void Starts_on_the_library()
    {
        var vm = Create();
        vm.Items.Count.ShouldBe(8); // five pages and the metronome (#148), Help and About at the bottom (#171, #172)
        vm.CurrentPage.Title.ShouldBe("Library");
    }

    [Fact]
    public void The_play_view_goes_back_to_the_page_it_was_opened_from()
    {
        // #54: "← Courses" when an exercise was opened from its course.
        var vm = Create();
        vm.Navigate(2);
        vm.CurrentPage.ShouldBe(vm.Courses);
        vm.OpenPlay(new Core.Music.Song { Metadata = new Core.Music.SongMetadata("Groove"), Measures = [Core.Music.SampleSongs.Groove()] }, "Groove", null);
        vm.Play.BackText.ShouldBe("Courses");
        vm.ClosePlay();
        vm.CurrentPage.ShouldBe(vm.Courses);
    }

    [Theory]
    [InlineData(1, "Library")]
    [InlineData(2, "Courses")]
    [InlineData(3, "Editor")]
    [InlineData(5, "Metronome")] // the sidebar's fifth item since #148; Ctrl+5 still opens Settings
    [InlineData(6, "Settings")]
    public void Navigate_selects_the_numbered_item(int number, string title)
    {
        var vm = Create();
        vm.Navigate(number);
        vm.CurrentPage.Title.ShouldBe(title);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Navigate_ignores_numbers_out_of_range(int number)
    {
        var vm = Create();
        vm.Navigate(number);
        vm.CurrentPage.Title.ShouldBe("Library");
    }

    [Fact]
    public void Changing_the_theme_applies_and_persists_it()
    {
        var settings = new SettingsPageViewModel(Store, _appliedThemes.Add, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore());
        settings.SelectedTheme = settings.Themes.Single(t => t.Theme == AppTheme.Dark);

        _appliedThemes.ShouldBe([AppTheme.Dark]);
        Store.Load().Theme.ShouldBe(AppTheme.Dark);
        new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()).Theme.ShouldBe(AppTheme.Dark);
    }

    [Fact]
    public async Task The_saved_midi_input_opens_at_start_unless_disconnected_or_missing() // #199
    {
        var midi = new FakeMidiInput { Ports = { "TD-27" } };
        Store.Save(new AppSettings { Midi = new Midi.MidiInputSettings { Port = "TD-27" } });
        var settings = new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), midi, new MemoryDeviceStore());
        await Eventually.True(() => midi.OpenPort == "TD-27", "The saved input was not opened at start.");
        settings.MidiService.OpenPort.ShouldBe("TD-27"); // without visiting Settings → MIDI & Mapping

        var disconnected = new FakeMidiInput { Ports = { "TD-27" } };
        Store.Save(new AppSettings { Midi = new Midi.MidiInputSettings { Port = "TD-27", Disconnected = true } });
        _ = new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), disconnected, new MemoryDeviceStore());
        await Task.Delay(100, TestContext.Current.CancellationToken);
        disconnected.Opened.ShouldBeEmpty(); // the user freed it for another app (#120)

        var unplugged = new FakeMidiInput();
        Store.Save(new AppSettings { Midi = new Midi.MidiInputSettings { Port = "TD-27" } });
        var quiet = new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), unplugged, new MemoryDeviceStore());
        await Task.Delay(100, TestContext.Current.CancellationToken);
        quiet.MidiService.OpenPort.ShouldBeNull(); // not plugged in: no error, the settings show it as before
    }

    [Fact]
    public void The_assistant_is_off_until_switched_on_and_the_snippet_names_the_installed_server() // #195
    {
        var settings = new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore());
        settings.AssistantEnabled.ShouldBeFalse();
        DevBridge.ProductBridge.IsEnabled(_dir).ShouldBeFalse();

        settings.AssistantEnabled = true;
        DevBridge.ProductBridge.IsEnabled(_dir).ShouldBeTrue(); // what the server and the app's bridge read
        new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()).AssistantEnabled.ShouldBeTrue();

        SettingsPageViewModel.AssistantServerPath.ShouldBe(Path.Combine(AppContext.BaseDirectory, "mcp", "Drumpilot.Mcp.exe"));
        using var snippet = System.Text.Json.JsonDocument.Parse(SettingsPageViewModel.AssistantSnippetFor(@"C:\Users\Jürgen\Drumpilot\mcp\Drumpilot.Mcp.exe"));
        snippet.RootElement.GetProperty("mcpServers").GetProperty("drumpilot").GetProperty("command").GetString()
            .ShouldBe(@"C:\Users\Jürgen\Drumpilot\mcp\Drumpilot.Mcp.exe"); // valid JSON with the path escaped
    }

    [Fact]
    public void The_colour_blind_palette_switches_the_feedback_colours_and_persists()
    {
        var changes = 0;
        void Count() => changes++;
        FeedbackPalette.Changed += Count;
        try
        {
            var settings = new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore());
            settings.ColourBlindFeedback.ShouldBeFalse();
            settings.ColourBlindFeedback = true;

            FeedbackPalette.IsColourBlind.ShouldBeTrue();
            FeedbackPalette.Current.ShouldBe(FeedbackPalette.OkabeIto);
            changes.ShouldBe(1);
            Store.Load().ColourBlindFeedback.ShouldBeTrue();
            new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()).ColourBlindFeedback.ShouldBeTrue();

            settings.ColourBlindFeedback = false;
            FeedbackPalette.Current.ShouldBe(FeedbackPalette.Normal);
            // Four colours that all differ, in both palettes.
            FeedbackPalette.OkabeIto.Distinct().Count().ShouldBe(4);
            FeedbackPalette.Normal.Distinct().Count().ShouldBe(4);
        }
        finally
        {
            FeedbackPalette.Changed -= Count;
            FeedbackPalette.Apply(false);
        }
    }

    [Fact]
    public void Theme_change_keeps_the_window_placement()
    {
        var placement = new WindowPlacement(10, 20, 1300, 800, Maximized: false);
        Store.Save(new AppSettings { MainWindow = placement });

        new SettingsPageViewModel(Store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()).Theme = AppTheme.Light;

        Store.Load().MainWindow.ShouldBe(placement);
    }
}
