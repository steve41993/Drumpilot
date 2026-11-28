using System.Globalization;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;

namespace Drumpilot.App.Tests;

/// <summary>#31: the difficulty presets, one global choice saved in the settings.</summary>
public sealed class DifficultyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;

    public DifficultyTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    public void Normal_by_default_and_a_choice_is_saved()
    {
        var vm = new DifficultyViewModel(_store);
        vm.Difficulty.ShouldBe(Difficulty.Normal);
        vm.Settings.ShouldBe(JudgingSettings.Normal);
        var changed = 0;
        vm.Changed += () => changed++;

        vm.SelectCommand.Execute(Difficulty.Hard);
        changed.ShouldBe(1);
        vm.Options.Single(o => o.IsSelected).Difficulty.ShouldBe(Difficulty.Hard);
        vm.WindowsText.ShouldBe("Perfect ±25 ms · Early/Late ±45 ms · missed beyond 95 ms");
        new DifficultyViewModel(_store).Settings.ShouldBe(JudgingSettings.Hard);
    }

    [Fact]
    public void D_cycles_through_all_presets()
    {
        var vm = new DifficultyViewModel(_store);
        var seen = Enumerable.Range(0, 5).Select(_ => { vm.Cycle(); return vm.Label; }).ToList();
        seen.ShouldBe(["Hard", "Pro", "Custom", "Easy", "Normal"]);
    }

    [Fact]
    public void Custom_windows_stay_in_range_and_in_order()
    {
        var vm = new DifficultyViewModel(_store) { Difficulty = Difficulty.Custom };
        vm.CustomPerfectMs = 25;
        vm.CustomHitMs = 70;
        vm.CustomMissedBeyondMs = 140;
        vm.Settings.ShouldBe(new JudgingSettings(25, 70, 140));

        vm.CustomPerfectMs = 80; // above Early/Late: the others move up
        (vm.CustomPerfectMs, vm.CustomHitMs, vm.CustomMissedBeyondMs).ShouldBe((80, 81, 140));
        vm.CustomPerfectMs = 1;
        vm.CustomPerfectMs.ShouldBe(DifficultyViewModel.MinMs);
        new DifficultyViewModel(_store).Settings.ShouldBe(new JudgingSettings(5, 81, 140));
    }

    [Fact]
    public void Presets_have_the_windows_of_judging_md()
    {
        JudgingSettings.Of(Difficulty.Easy).ShouldBe(new JudgingSettings(55, 95, 155));
        JudgingSettings.Of(Difficulty.Pro).ShouldBe(new JudgingSettings(15, 30, 65));
        JudgingSettings.Of(Difficulty.Custom).ShouldBeNull();
    }
}
