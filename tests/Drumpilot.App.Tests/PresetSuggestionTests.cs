using Drumpilot.App.Services;
using Drumpilot.Core.Judging;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#113: the run summary suggests another preset after the last 5 runs on the current one.</summary>
public sealed class PresetSuggestionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);

    private static string Label(Difficulty d) => d.ToString();

    private static PracticeRun Run(int minute, double perfectShare, int bpm = 96, string difficulty = "Normal", RunMode mode = RunMode.Practice,
        int notes = 100) => new()
    {
        Id = minute,
        Title = "Groove",
        Settings = "{}",
        Difficulty = difficulty,
        Mode = mode,
        Bpm = bpm,
        EndedAt = Start.AddMinutes(minute),
        Notes = notes,
        Perfect = (int)Math.Round(notes * perfectShare),
    };

    private static List<PracticeRun> Runs(params double[] shares) => shares.Select((s, i) => Run(i, s)).ToList();

    [Fact]
    public void Five_runs_of_95_percent_Perfect_at_the_goal_tempo_suggest_the_next_harder_preset()
    {
        var s = PresetSuggestion.For(Runs(0.95, 0.97, 1, 0.96, 0.99), Difficulty.Normal, Label, 96, 100).ShouldNotBeNull();
        (s.To, s.IsHarder).ShouldBe((Difficulty.Hard, true));
        s.Text.ShouldBe("5 runs in a row with 95 % Perfect or more on Normal at the goal tempo: ready for Hard?");
        s.ButtonText.ShouldBe("Switch to Hard");
    }

    [Fact]
    public void Five_runs_below_60_percent_Perfect_suggest_the_next_easier_preset()
    {
        var runs = Runs(0.5, 0.59, 0.3, 0.55, 0.1).Select(r => { r.Difficulty = "Hard"; return r; });
        var s = PresetSuggestion.For(runs, Difficulty.Hard, Label, 96, 100).ShouldNotBeNull();
        (s.To, s.IsHarder).ShouldBe((Difficulty.Normal, false));
    }

    [Fact]
    public void Only_the_last_five_runs_count_and_all_of_them_must_agree()
    {
        PresetSuggestion.For(Runs(0.99, 0.99, 0.99, 0.99), Difficulty.Normal, Label, 96, 100).ShouldBeNull(); // only 4
        PresetSuggestion.For(Runs(0.99, 0.99, 0.94, 0.99, 0.99), Difficulty.Normal, Label, 96, 100).ShouldBeNull(); // one below
        PresetSuggestion.For(Runs(0.5, 0.99, 0.99, 0.99, 0.99, 0.99), Difficulty.Normal, Label, 96, 100).ShouldNotBeNull(); // the oldest is past
        PresetSuggestion.For(Runs(0.5, 0.5, 0.5, 0.5, 0.7), Difficulty.Normal, Label, 96, 100).ShouldBeNull();
    }

    [Fact]
    public void Slower_than_the_goal_tempo_is_not_ready_for_harder()
    {
        var runs = Runs(0.99, 0.99, 0.99, 0.99).Append(Run(10, 0.99, bpm: 90)).ToList();
        PresetSuggestion.For(runs, Difficulty.Normal, Label, 96, 100).ShouldBeNull();
        PresetSuggestion.For(runs, Difficulty.Normal, Label, 90, 100).ShouldNotBeNull(); // a goal of 90
    }

    [Fact]
    public void Runs_on_other_presets_runs_shorter_than_one_pass_Perform_and_wait_mode_do_not_count()
    {
        var runs = Runs(0.99, 0.99, 0.99, 0.99);
        foreach (var other in new[]
                 {
                     Run(20, 0.99, difficulty: "Hard"), Run(21, 0.99, notes: 40), Run(22, 0.99, mode: RunMode.Perform), Run(23, 0.99, mode: RunMode.Wait),
                 })
            PresetSuggestion.For(runs.Append(other), Difficulty.Normal, Label, 96, 100).ShouldBeNull();
    }

    [Fact]
    public void There_is_nothing_beyond_Pro_and_Easy_and_nothing_for_custom_windows()
    {
        PresetSuggestion.For(Runs(0.99, 0.99, 0.99, 0.99, 0.99).Select(r => { r.Difficulty = "Pro"; return r; }), Difficulty.Pro, Label, 96, 100).ShouldBeNull();
        PresetSuggestion.For(Runs(0.1, 0.1, 0.1, 0.1, 0.1).Select(r => { r.Difficulty = "Easy"; return r; }), Difficulty.Easy, Label, 96, 100).ShouldBeNull();
        PresetSuggestion.For(Runs(0.99, 0.99, 0.99, 0.99, 0.99).Select(r => { r.Difficulty = "Custom"; return r; }), Difficulty.Custom, Label, 96, 100).ShouldBeNull();
    }
}
