using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#17: saving from the editor, the library list, opening items with the unsaved-changes question.</summary>
public sealed class LibraryFlowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly StubDialogs _dialogs = new();
    private readonly LibraryService _library;
    private readonly EditorPageViewModel _editor;
    private readonly LibraryPageViewModel _page;

    public LibraryFlowTests()
    {
        _library = TestLibrary.Create(_dir);
        var commands = new CommandRegistry();
        _editor = new EditorPageViewModel(commands, new NotationPreferences(new SettingsStore(Path.Combine(_dir, "settings.json"))), _library, _dialogs);
        _page = new LibraryPageViewModel(commands, _library, _dialogs, _editor.OpenAsync);
        _page.RefreshAsync().GetAwaiter().GetResult(); // the app starts this on the dispatcher
    }

    public void Dispose()
    {
        TempDirectory.Delete(_dir);
    }

    private bool Settled() => !_page.IsLoading && !_library.IsBusy;

    private static Song Song(string title, params string[] tags) => new()
    {
        Metadata = new SongMetadata(title) { Tags = tags },
        Measures = [SampleSongs.Groove()],
    };

    [Fact]
    public async Task Saving_adds_a_technique_once_and_then_updates_it()
    {
        await Eventually.True(() => _page.EmptyText.Length > 0); // empty library
        _editor.Load(Song("Groove"));
        await _editor.Save();
        _editor.IsDirty.ShouldBeFalse();
        await Eventually.True(() => _page.Items.Count == 1);
        _page.Items[0].ShouldSatisfyAllConditions(r => r.Title.ShouldBe("Groove"), r => r.IsTechnique.ShouldBeTrue(), r => r.Source.ShouldBe("Editor"));

        _editor.SongTitle = "Groove 2";
        await _editor.Save();
        await Eventually.True(() => _page.Items.Count == 1 && _page.Items[0].Title == "Groove 2");
        (await _library.ListAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_second_save_while_the_first_one_runs_updates_the_same_item()
    {
        _editor.Load(Song("Groove"));
        var first = _editor.Save();
        _editor.SongTitle = "Groove changed";
        var second = _editor.Save(); // e.g. "Save" in the unsaved-changes question right after Ctrl+S
        await Task.WhenAll(first, second);
        var items = await _library.ListAsync();
        items.Select(i => i.Title).ShouldBe(["Groove changed"]);
    }

    [Fact]
    public async Task Opening_with_unsaved_changes_asks_and_follows_the_answer()
    {
        var id = await _library.AddAsync(Song("Stored"), LibraryItemType.Song);
        _editor.Load(Song("Draft"));
        _editor.SongTitle = "Draft changed"; // unsaved

        _dialogs.Answer = DialogChoice.Cancel;
        (await _editor.OpenAsync(id)).ShouldBeFalse();
        _editor.Song.Metadata.Title.ShouldBe("Draft changed");
        _dialogs.Asked.Count.ShouldBe(1);

        _dialogs.Answer = DialogChoice.Secondary; // discard
        (await _editor.OpenAsync(id)).ShouldBeTrue();
        _editor.Song.Metadata.Title.ShouldBe("Stored");
        _editor.ItemType.ShouldBe(LibraryItemType.Song);
        (await _library.ListAsync()).Count.ShouldBe(1);

        _editor.SongTitle = "Stored, edited";
        _dialogs.Answer = DialogChoice.Primary; // save, then open a new exercise
        (await _editor.OpenAsync(null)).ShouldBeTrue();
        (await _library.LoadAsync(id))!.Metadata.Title.ShouldBe("Stored, edited");
        _editor.LibraryItemId.ShouldBeNull();
        _editor.Song.Measures.Count.ShouldBe(1);
        _editor.IsDirty.ShouldBeFalse();
    }

    [Fact]
    public async Task Filter_search_and_tag_chips_narrow_the_list()
    {
        await _library.AddAsync(Song("Funk Groove", "Funk", "Grooves"), LibraryItemType.Technique);
        await _library.AddAsync(Song("Rock Song", "Rock"), LibraryItemType.Song);
        await _library.AddAsync(Song("Funk Fill", "Funk", "Fills"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Items.Count == 3 && !_page.IsLoading && !_library.IsBusy); // no refresh left to rebuild the chips meanwhile

        _page.AllText.ShouldBe("All 3");
        _page.SongsText.ShouldBe("Songs 1");
        _page.Tags[0].Name.ShouldBe("Funk"); // most used first

        _page.Filter = LibraryFilter.Techniques;
        _page.Items.Select(r => r.Title).ShouldBe(["Funk Fill", "Funk Groove"]); // last changed first
        _page.ToggleTagCommand.Execute(_page.Tags.Single(t => t.Name == "Fills"));
        _page.Items.Select(r => r.Title).ShouldBe(["Funk Fill"]);

        _page.ToggleTagCommand.Execute(_page.Tags.Single(t => t.Name == "Fills"));
        _page.Filter = LibraryFilter.All;
        _page.SearchText = "rock";
        _page.Items.Select(r => r.Title).ShouldBe(["Rock Song"]);
        _page.SearchText = "nothing like this";
        _page.EmptyText.ShouldNotBeEmpty();

        _page.SearchText = "";
        _page.SelectedSort = _page.SortOptions.Single(o => o.ByTitle);
        _page.Items.Select(r => r.Title).ShouldBe(["Funk Fill", "Funk Groove", "Rock Song"]);
    }

    [Fact]
    public async Task Type_and_tags_are_edited_in_the_detail_panel()
    {
        var id = await _library.AddAsync(Song("Groove"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Selected?.Id == id && _page.SelectedSong is not null);
        _page.PreviewSong!.Measures.Count.ShouldBe(1);

        _page.SelectedType = LibraryItemType.Song;
        _page.AddTag("Rock").ShouldBeTrue();
        _page.AddTag(" Beginner ").ShouldBeTrue();
        _page.AddTag("rock").ShouldBeFalse(); // #161: case does not count
        await Eventually.True(() => _page.Selected is { IsTechnique: false } row && row.Entry.Tags.Count == 2);
        _page.Tags.Select(t => t.Name).ShouldBe(["Beginner", "Rock"], ignoreOrder: true);
        _page.ItemTags.ShouldBe(["Rock", "Beginner"]);
    }

    [Fact]
    public async Task Tags_are_chips_that_suggest_the_library_s_tags_by_use_and_keep_their_first_spelling()
    {
        // #161: × removes a chip, the add box suggests the tags the item does not have yet, most used first.
        await _library.AddAsync(Song("A") with { Metadata = new SongMetadata("A") { Tags = ["Funk", "Fills"] } }, LibraryItemType.Technique);
        await _library.AddAsync(Song("B") with { Metadata = new SongMetadata("B") { Tags = ["Funk"] } }, LibraryItemType.Technique);
        var id = await _library.AddAsync(Song("C"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Items.Count == 3);
        _page.Selected = _page.Items.Single(r => r.Id == id);
        _page.TagSuggestions.ShouldBe([new TagSuggestion("Funk", 2), new TagSuggestion("Fills", 1)]);

        _page.AddTag("funk").ShouldBeTrue();
        _page.ItemTags.ShouldBe(["Funk"]); // the library's spelling
        _page.TagSuggestions.Select(t => t.Name).ShouldBe(["Fills"]);
        await Eventually.True(() => _page.Items.Single(r => r.Id == id).Entry.Tags.SequenceEqual(["Funk"]));
        _page.Tags.Single(t => t.Name == "Funk").ShouldNotBeNull();

        _page.Selected = _page.Items.Single(r => r.Id == id);
        _page.RemoveTagCommand.Execute("Funk");
        _page.ItemTags.ShouldBeEmpty();
        await Eventually.True(() => _page.Items.Single(r => r.Id == id).Entry.Tags.Count == 0);

        _page.Selected = _page.Items.Single(r => r.Id == id);
        _page.AddTag("Fills");
        _page.RemoveLastTag(); // Backspace in the empty box
        _page.ItemTags.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_selected_song_is_exported_with_its_library_title()
    {
        // #80: Export… writes the file and says so; the title and artist are the item's, the file reads back as the same song.
        var id = await _library.AddAsync(Song("Groove"), LibraryItemType.Song);
        await Eventually.True(() => _page.Selected?.Id == id && _page.SelectedSong is not null);
        _page.TitleText = "Funk: Groove";
        _page.ArtistText = "Me";
        await Eventually.True(() => _page.Selected is { Title: "Funk: Groove" } row && row.Entry.Artist == "Me");
        _page.ExportFileName(Notation.Export.ExportFormat.GuitarPro).ShouldBe("Funk_ Groove.gp");

        var path = Path.Combine(_dir, "export.gp");
        await _page.ExportFileAsync(Notation.Export.ExportFormat.GuitarPro, path);
        _page.FileExportText.ShouldBe("Saved export.gp.");
        _page.FileExportFailed.ShouldBeFalse();
        var file = Notation.Import.FileImport.Read(File.ReadAllBytes(path), path);
        (file.Title, file.Artist, file.Bars).ShouldBe(("Funk: Groove", "Me", 1));

        await _page.ExportFileAsync(Notation.Export.ExportFormat.Midi, Path.Combine(_dir, "missing", "export.mid"));
        _page.FileExportFailed.ShouldBeTrue(); // a folder that is not there: the message, no crash

        // #178: the sheet music as a PDF, and Print… writes it to open in the PDF viewer.
        _page.PdfFileName.ShouldBe("Funk_ Groove.pdf");
        await _page.ExportPdfAsync(Path.Combine(_dir, "sheet.pdf"));
        (_page.FileExportText, _page.FileExportFailed).ShouldBe(("Saved sheet.pdf.", false));
        File.ReadAllBytes(Path.Combine(_dir, "sheet.pdf"))[..5].ShouldBe("%PDF-"u8.ToArray());
        var print = await _page.PreparePrintAsync();
        File.Exists(print).ShouldBeTrue();
        _page.FileExportText.ShouldStartWith("Funk_ Groove.pdf is open in your PDF viewer");
    }

    [Fact]
    public async Task Title_artist_and_goal_are_edited_in_the_detail_panel()
    {
        // #39: rename (F2 moves the focus to the title) and the BPM goal of a technique.
        var id = await _library.AddAsync(Song("Groove"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Selected?.Id == id);
        _page.IsTechniqueSelected.ShouldBeTrue();
        string? focused = null;
        _page.FocusRequested += (_, target) => focused = target;
        _page.TitleText = "   ";
        _page.TitleText = "Funky Groove";
        _page.ArtistText = "Me";
        _page.GoalValue = 110;
        await Eventually.True(() => _page.Selected is { Title: "Funky Groove" } row && row.Entry.Artist == "Me" && row.Entry.BpmGoal == 110);
        (await _library.LoadAsync(id))!.Metadata.Title.ShouldBe("Funky Groove");
        _page.TempoTileValue.ShouldBe("110 BPM");
        _page.GoalValue.ShouldBe(110);
    }

    [Fact]
    public async Task A_technique_has_its_pass_rule_and_strictness_in_the_detail_panel()
    {
        // #52: the defaults until changed; "By type" stores no strictness of its own.
        var id = await _library.AddAsync(Song("Paradiddle"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Selected?.Id == id);
        (_page.PassRuns, _page.PassAccuracy, _page.PassMaxMissed).ShouldBe((3, 90, 0));
        _page.PassRuleText.ShouldBe("Pass rule: ≥ 90 % · at most 0 missed · 3 runs in a row");
        _page.SelectedStrictness!.Value.ShouldBeNull();

        _page.PassRuns = 5;
        await Eventually.True(() => _page.Selected?.Entry.PassRule.Runs == 5 && Settled()); // without a UI thread a late refresh would fill the fields while the next edit lands
        _page.PassAccuracy = 95;
        await Eventually.True(() => _page.Selected?.Entry.PassRule == new Core.Practice.PassRule(5, 0.95, 0) && Settled());
        _page.PassRuleText.ShouldBe("Pass rule: ≥ 95 % · at most 0 missed · 5 runs in a row");
        _page.SelectedStrictness = _page.StrictnessChoices.Single(c => c.Value == Core.Judging.Strictness.Lenient);
        await Eventually.True(() => _page.Selected?.Entry.Strictness == Core.Judging.Strictness.Lenient);
    }

    [Fact]
    public async Task A_section_of_a_song_becomes_a_technique_linked_to_it()
    {
        // #55: the sample's Fill section (bars 3–4) as an exercise of its own.
        var songId = await _library.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        await Eventually.True(() => _page.Selected?.Id == songId && _page.SelectedSong?.Metadata.Title == "Rock Groove with Fill" && _page.ExportChoices.Count == 3);
        _page.ExportBarCount.ShouldBe(4);
        _page.ExportChoices.Select(c => c.Text).ShouldBe(["Groove · 1–2", "Fill · 3–4", "Whole song · 1–4"]);
        _page.ExportChoice = _page.ExportChoices[1];
        (_page.ExportFirstBar, _page.ExportLastBar, _page.ExportTitle, _page.ExportGoal).ShouldBe((3, 4, "Rock Groove with Fill – Fill", 96));
        _page.ExportGoal = 120;
        _page.ExportTitle = "Tom fill";

        await _page.ExportSectionCommand.ExecuteAsync(null);
        await Eventually.True(() => _page.Selected is { Title: "Tom fill" } && _page.SelectedSong?.Metadata.Title == "Tom fill"); // the detail loads after the selection
        var entry = _page.Selected!.Entry;
        (entry.Type, entry.BpmGoal, entry.Origin).ShouldBe((LibraryItemType.Technique, 120.0, new ExcerptOrigin(songId, 2, 3)));
        _page.SelectedSong!.Measures.Count.ShouldBe(2);
        _page.OriginText.ShouldBe("From Rock Groove with Fill · bars 3–4");

        await _page.OpenOriginCommand.ExecuteAsync(null);
        _page.Selected!.Id.ShouldBe(songId);
        _page.HasOrigin.ShouldBeFalse();
    }

    [Fact]
    public async Task Deleting_asks_first()
    {
        await _library.AddAsync(Song("Groove"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Selected is not null);

        _dialogs.Answer = DialogChoice.Cancel;
        await _page.DeleteCommand.ExecuteAsync(null);
        (await _library.ListAsync()).Count.ShouldBe(1);

        _dialogs.Answer = DialogChoice.Primary;
        await _page.DeleteCommand.ExecuteAsync(null);
        await Eventually.True(() => _page.Items.Count == 0);
        _dialogs.Asked.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Clearing_the_history_asks_and_keeps_the_item() // #210
    {
        var id = await _library.AddAsync(Song("Groove"), LibraryItemType.Technique);
        await Eventually.True(() => _page.Selected is not null);
        _page.ClearHistoryCommand.CanExecute(null).ShouldBeFalse(); // never practised

        await _library.RecordCleanTempoAsync(id, 90);
        await Eventually.True(() => _page.Selected?.Entry.BestCleanBpm == 90 && _page.ClearHistoryCommand.CanExecute(null));
        _dialogs.Answer = DialogChoice.Primary;
        await _page.ClearHistoryCommand.ExecuteAsync(null);

        _dialogs.Asked.Single().Title.ShouldBe("Clear history");
        await Eventually.True(() => _page.Selected?.Entry.BestCleanBpm is null && !_page.ClearHistoryCommand.CanExecute(null));
        _page.Items.Single().Title.ShouldBe("Groove"); // the item stays
    }

    [Fact]
    public async Task Edit_opens_the_selected_item_in_the_editor_of_the_main_window()
    {
        var main = new MainWindowViewModel(new SettingsPageViewModel(new SettingsStore(Path.Combine(_dir, "main.json")), _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()),
            new CommandRegistry(), _library);
        await main.Library.RefreshAsync();
        await _library.AddAsync(Song("Groove"), LibraryItemType.Technique);
        await Eventually.True(() => main.Library.Selected is not null);
        await main.Library.EditCommand.ExecuteAsync(null);
        main.CurrentPage.ShouldBe(main.Editor);
        main.Editor.Song.Metadata.Title.ShouldBe("Groove");
    }
}
