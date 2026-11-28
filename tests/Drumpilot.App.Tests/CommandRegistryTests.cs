using Avalonia.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Tests;

public class CommandRegistryTests
{
    private readonly List<string> _executed = [];

    private CommandRegistry Registry()
    {
        var r = new CommandRegistry();
        r.Register("global.help", "Help", "F1", CommandScope.Global, () => _executed.Add("help"));
        r.Register("play.toggle", "Play / stop", "Space", CommandScope.Play, () => _executed.Add("play"));
        r.Register("editor.toggleNote", "Toggle note", "Return", CommandScope.Editor, () => _executed.Add("note"));
        r.Register("editor.save", "Save", "Ctrl+S", CommandScope.Editor, () => _executed.Add("save"));
        return r;
    }

    [Fact]
    public void Executes_commands_of_the_active_scope_and_global_ones()
    {
        var r = Registry();
        r.TryExecute(Key.Space, KeyModifiers.None, CommandScope.Play, textInputFocused: false).ShouldBeTrue();
        r.TryExecute(Key.F1, KeyModifiers.None, CommandScope.Play, textInputFocused: false).ShouldBeTrue();
        _executed.ShouldBe(["play", "help"]);
    }

    [Fact]
    public void Ignores_commands_of_other_scopes()
    {
        var r = Registry();
        r.TryExecute(Key.Space, KeyModifiers.None, CommandScope.Editor, textInputFocused: false).ShouldBeFalse();
        _executed.ShouldBeEmpty();
    }

    [Fact]
    public void Modifiers_must_match_exactly() =>
        Registry().TryExecute(Key.S, KeyModifiers.None, CommandScope.Editor, textInputFocused: false).ShouldBeFalse();

    [Fact]
    public void Plain_keys_belong_to_a_focused_text_box_but_modified_keys_still_work()
    {
        var r = Registry();
        r.TryExecute(Key.Return, KeyModifiers.None, CommandScope.Editor, textInputFocused: true).ShouldBeFalse();
        r.TryExecute(Key.S, KeyModifiers.Control, CommandScope.Editor, textInputFocused: true).ShouldBeTrue();
        r.TryExecute(Key.F1, KeyModifiers.None, CommandScope.Editor, textInputFocused: true).ShouldBeTrue();
        _executed.ShouldBe(["save", "help"]);
    }

    [Fact]
    public void Duplicate_ids_are_rejected() =>
        Should.Throw<InvalidOperationException>(() => Registry().Register("editor.save", "Again", "Ctrl+Shift+S", CommandScope.Editor, () => { }));

    [Fact]
    public void Same_gesture_in_overlapping_scopes_is_a_conflict()
    {
        var r = Registry();
        r.Register("editor.help", "Editor help", "F1", CommandScope.Editor, () => { });   // clashes with global F1
        r.Register("play.save", "Save run", "Ctrl+S", CommandScope.Play, () => { });       // same gesture, different view: fine
        r.Conflicts().Select(c => (c.First.Id, c.Second.Id)).ShouldBe([("global.help", "editor.help")]);
    }

    [Fact]
    public void Commands_registered_by_the_app_have_no_conflicts()
    {
        var registry = new CommandRegistry();
        var store = new SettingsStore(Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"), "settings.json"));
        _ = new MainWindowViewModel(new SettingsPageViewModel(store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()), registry, TestLibrary.Create());
        registry.Register("window.fullScreen", "Toggle fullscreen", "F11", CommandScope.Global, () => { });

        registry.Conflicts().ShouldBeEmpty();
        registry.Commands.Count.ShouldBe(110); // 5 navigation, settings, cheat sheet, fullscreen, 20 editor (#13), 12 note types + 3 sticking (#14), triplet beat (#15), save + 3 library (#17), clear sticking (#96), brush off + clear types - normal (#99), apply brush (#100), 9 play view (#22), practise (#22), play bar / from bar / loop - apply brush (#23), play song + practise (#106), mixer (#108), reset score (#29), kit input (#84), difficulty (#31), settings back (#117), import + 4 review (#38), rename + search (#39), practice / perform + library perform (#40), loop + A + B + section (#41), tempo trainer (#42), wait mode (#43), gap click (#44), scroll mode (#45), score on/off (#46), strictness (#47), courses: continue, perform, new, move up + down (#54), align: play, tap, cancel, save (#64), editor recording switch (#158), drumless alignment: play, cancel, save (#169), record (#72), help (#171), metronome: page, start / stop, tap, faster, slower (#148), bookshelf (#201)
    }

    [Theory]
    [InlineData("Ctrl+D1", "Ctrl+1")]
    [InlineData("Ctrl+OemComma", "Ctrl+,")]
    [InlineData("Shift+R", "Shift+R")]
    [InlineData("F11", "F11")]
    [InlineData("Space", "Space")]
    [InlineData("Escape", "Esc")]
    [InlineData("Left", "←")]
    public void Gestures_are_formatted_for_people(string gesture, string text) =>
        CommandRegistry.Format(KeyGesture.Parse(gesture)).ShouldBe(text);

    [Fact]
    public void Tooltips_show_the_shortcut()
    {
        var r = new CommandRegistry();
        var vm = new MainWindowViewModel(new SettingsPageViewModel(new SettingsStore(Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"), "s.json")), _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()), r, TestLibrary.Create());
        vm.Items[0].ToolTip.ShouldBe("Library (Ctrl+1)");
    }

    [Fact]
    public void Cheat_sheet_lists_global_commands_and_those_of_the_current_view()
    {
        var r = new CommandRegistry();
        var vm = new MainWindowViewModel(new SettingsPageViewModel(new SettingsStore(Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"), "s.json")), _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()), r, TestLibrary.Create());
        r.Register("editor.test", "Test", "Ctrl+Shift+F12", CommandScope.Editor, () => { });

        vm.CheatSheet.ShouldNotContain(c => c.Id == "editor.test");
        vm.Navigate(3); // Editor
        vm.CheatSheet.ShouldContain(c => c.Id == "editor.test");
    }
}

public class AlternativeGestureTests
{
    [Theory]
    [InlineData(Key.OemPlus, KeyModifiers.Control)]                      // German layout: "+" is its own key
    [InlineData(Key.OemPlus, KeyModifiers.Control | KeyModifiers.Shift)] // US layout: "+" is Shift+=
    [InlineData(Key.Add, KeyModifiers.Control)]                          // numpad
    public void Any_listed_gesture_executes_the_command(Key key, KeyModifiers modifiers)
    {
        var r = new CommandRegistry();
        var runs = 0;
        r.Register("zoomIn", "Zoom in", ["Ctrl+OemPlus", "Ctrl+Shift+OemPlus", "Ctrl+Add"], CommandScope.Editor, () => runs++);

        r.TryExecute(key, modifiers, CommandScope.Editor, textInputFocused: false).ShouldBeTrue();
        runs.ShouldBe(1);
        r.Get("zoomIn").GestureText.ShouldBe("Ctrl+Plus");
    }

    [Fact]
    public void Alternatives_take_part_in_conflict_detection()
    {
        var r = new CommandRegistry();
        r.Register("zoomIn", "Zoom in", ["Ctrl+OemPlus", "Ctrl+Add"], CommandScope.Editor, () => { });
        r.Register("other", "Other", "Ctrl+Add", CommandScope.Editor, () => { });
        r.Conflicts().ShouldHaveSingleItem();
    }
}
