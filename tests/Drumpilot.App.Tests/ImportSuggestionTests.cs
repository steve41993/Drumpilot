using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

/// <summary>#128: an assistant's cleanup suggestions in the import review, accepted or rejected by the player.</summary>
public sealed class ImportSuggestionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly ImportService _import;

    public ImportSuggestionTests() => _import = new ImportService(TestLibrary.Create(_dir));

    public void Dispose() => TempDirectory.Delete(_dir);

    private static string Fixture(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Drumpilot.slnx")))
            dir = dir.Parent;
        return Path.Combine(dir.FullName, "testdata", "public", "import", name);
    }

    private async Task<ImportPageViewModel> OpenAsync()
    {
        var page = new ImportPageViewModel(new CommandRegistry(), _import, null, () => { }, (_, _, _) => { }, _ => Task.CompletedTask);
        page.Load(await _import.OpenAsync(Fixture("stacked-cymbals.musicxml")));
        return page;
    }

    [Fact]
    public async Task Suggestions_point_at_notes_and_change_the_song_only_when_accepted()
    {
        // stacked-cymbals: bar 1 has Crash, Crash 2 and Splash on beat 1, bar 2 Crash and Ride.
        var page = await OpenAsync();
        var bar1 = page.Converted!.Measures[0];
        bar1.Notes.Where(n => n.Offset == 0).Select(n => n.Instrument).ShouldContain(DrumInstrument.Splash);
        var (added, refused) = page.AddSuggestions(
        [
            new NoteSuggestion(1, 0, DrumInstrument.Splash, null, null, Remove: true, "Three crashes at once", 0.9),
            new NoteSuggestion(1, 0, DrumInstrument.Crash2, null, null, Remove: true, "Three crashes at once", 0.7),
            new NoteSuggestion(2, 0, DrumInstrument.Ride, null, null, Remove: false, "Crash and ride together: intended?", 0.3),
            new NoteSuggestion(2, 960, DrumInstrument.Tom4, DrumInstrument.Tom1, null, false, "no such note", 0.9),
        ]);
        (added, refused.Single()).ShouldBe((3, "Suggestion 4: bar 2 has no Tom4 at offset 960."));
        page.Suggestions.Select(s => s.Text).ShouldBe(["Bar 1, beat 1: Splash – remove", "Bar 1, beat 1: Crash 2 – remove", "Bar 2, beat 1: Ride"]);
        page.SuggestionsText.ShouldBe("3 · 0 accepted · 0 rejected");
        page.Suggestions[2].CanAccept.ShouldBeFalse(); // a flag only
        page.SuggestionHeads!.Values.Order().ShouldBe([0, 1, 2]); // sure, likely, a flag: highlighted in the preview

        page.Result!.Measures[0].Notes.ShouldContain(n => n.Instrument == DrumInstrument.Splash); // nothing changed yet
        page.AcceptAllSuggestionsCommand.Execute(null);
        page.Suggestions.Select(s => s.State).ShouldBe([SuggestionState.Accepted, SuggestionState.Accepted, SuggestionState.Open]);
        page.Result!.Measures[0].Notes.ShouldNotContain(n => n.Instrument == DrumInstrument.Splash || n.Instrument == DrumInstrument.Crash2);
        page.Preview!.Measures[0].Notes.ShouldNotContain(n => n.Instrument == DrumInstrument.Splash);
        page.ClusterBars.Select(b => b.Label).ShouldBe(["Bar 2"]); // bar 1 can be played now (#127)

        page.AcceptSuggestionCommand.Execute(page.Suggestions[1]); // answering again takes it back
        page.Suggestions[1].IsOpen.ShouldBeTrue();
        page.Result!.Measures[0].Notes.ShouldContain(n => n.Instrument == DrumInstrument.Crash2);
        page.RejectAllSuggestionsCommand.Execute(null);
        page.SuggestionsText.ShouldBe("3 · 1 accepted · 2 rejected");
        page.SuggestionHeads.ShouldBeEmpty();

        page.ShowSuggestionCommand.Execute(page.Suggestions[2]);
        page.PreviewTitle.ShouldStartWith("Preview · Bar 2");
    }

    [Fact]
    public async Task A_new_file_starts_without_suggestions()
    {
        var page = await OpenAsync();
        page.AddSuggestions([new NoteSuggestion(1, 0, DrumInstrument.Splash, null, null, true, "x", 0.9)]);
        page.Load(await _import.OpenAsync(Fixture("drums-and-piano.musicxml")));
        page.HasSuggestions.ShouldBeFalse();
    }
}
