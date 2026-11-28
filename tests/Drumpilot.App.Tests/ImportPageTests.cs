using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#38: the import review — drum track, sounds without a voice, start bar, preview, add or discard.</summary>
public sealed class ImportPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;
    private readonly ImportService _import;
    private readonly List<int> _added = [];
    private int _closed;

    public ImportPageTests()
    {
        _library = TestLibrary.Create(_dir);
        _import = new ImportService(_library);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private static string Fixture
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir!.FullName, "Drumpilot.slnx")))
                dir = dir.Parent;
            return Path.Combine(dir.FullName, "testdata", "public", "import", "drums-and-piano.musicxml");
        }
    }

    private async Task<ImportPageViewModel> OpenAsync()
    {
        var page = new ImportPageViewModel(new CommandRegistry(), _import, null, () => _closed++, (_, _, _) => { },
            id => { _added.Add(id); return Task.CompletedTask; });
        page.Load(await _import.OpenAsync(Fixture));
        return page;
    }

    [Fact]
    public async Task The_drum_track_is_proposed_and_a_sound_without_a_voice_blocks_adding()
    {
        var page = await OpenAsync();
        page.SelectedTrack!.Track.Index.ShouldBe(1);
        page.Tracks.Count.ShouldBe(2);
        page.Sections.Select(s => s.Label).ShouldBe(["Intro · 1–1", "Verse · 2–2"]);
        page.Sounds.Select(s => s.Name).ShouldBe(["Open Hi Conga"]);
        page.HasOpenSounds.ShouldBeTrue();
        page.AddCommand.CanExecute(null).ShouldBeFalse();
        page.PractiseCommand.CanExecute(null).ShouldBeFalse();

        page.Sounds[0].Choice = page.VoiceChoices.First(c => c.Sound?.Instrument == DrumInstrument.Tom1);
        page.HasOpenSounds.ShouldBeFalse();
        page.AddCommand.CanExecute(null).ShouldBeTrue();
        page.Result!.Measures.SelectMany(m => m.Notes).ShouldContain(n => n.Instrument == DrumInstrument.Tom1);
    }

    [Fact]
    public async Task Bars_that_may_not_be_playable_are_listed_and_marked_in_the_preview()
    {
        // #127: bar 1 needs three hands, bar 2 stacks two cymbals; bar 3 can be played.
        var page = new ImportPageViewModel(new CommandRegistry(), _import, null, () => _closed++, (_, _, _) => { },
            id => { _added.Add(id); return Task.CompletedTask; });
        page.Load(await _import.OpenAsync(Path.Combine(Path.GetDirectoryName(Fixture)!, "stacked-cymbals.musicxml")));
        page.HasClusters.ShouldBeTrue();
        page.ClustersText.ShouldStartWith("2 position(s) in 2 bar(s)");
        page.ClusterBars.Select(b => b.Label).ShouldBe(["Bar 1", "Bar 2"]);
        page.ClusterBars[0].Details.ShouldBe("Beat 1: Crash + Crash 2 + Splash + Kick (more than four limbs)");
        page.ClusterBars[1].Details.ShouldBe("Beat 1: Crash + Ride + Kick (several cymbals at once)");
        page.PreviewWarnings.ShouldBe([0, 1]);

        page.ShowClusterBarCommand.Execute(page.ClusterBars[1]); // the preview from that bar
        page.PreviewTitle.ShouldBe("Preview · Bar 2 (bars 2–3)");
        page.PreviewWarnings.ShouldBe([0]);

        page.StartBar = 2; // bars before the start are left out
        page.ClusterBars.Select(b => b.Label).ShouldBe(["Bar 2"]);
        page.StartBar = 3;
        page.HasClusters.ShouldBeFalse();
        page.AddCommand.CanExecute(null).ShouldBeTrue(); // only a warning: nothing is changed or blocked
    }

    [Fact]
    public async Task Ignored_sounds_are_left_out_and_the_choice_survives_a_track_change()
    {
        var page = await OpenAsync();
        var notes = page.Result!.Measures.Sum(m => m.Notes.Count);
        page.Sounds[0].Choice = page.VoiceChoices[^1]; // Ignore
        page.AddCommand.CanExecute(null).ShouldBeTrue();
        page.Result!.Measures.Sum(m => m.Notes.Count).ShouldBe(notes);

        page.SelectedTrack = page.Tracks[0]; // the piano: no drum sounds of its own
        page.SelectedTrack = page.Tracks[1];
        page.Sounds.Count.ShouldBe(1);
        page.Sounds[0].IsOpen.ShouldBeTrue(); // a new track starts undecided
    }

    [Fact]
    public async Task Add_stores_the_edited_metadata_from_the_start_bar_and_reports_the_item()
    {
        var page = await OpenAsync();
        page.Sounds[0].Choice = page.VoiceChoices[^1];
        page.SongTitle = "Renamed";
        page.Artist = " Someone ";
        page.Tags = "funk, Groove, funk";
        page.SetTypeCommand.Execute(LibraryItemType.Technique);
        page.StartBar = 2;
        page.Result!.Measures.Count.ShouldBe(1);
        page.Result.Sections.ShouldBe([new Section("Verse", 0, 0)]);

        await page.AddCommand.ExecuteAsync(null);
        (_closed, _added.Count).ShouldBe((1, 1));
        var entry = (await _library.FindAsync(_added[0]))!;
        (entry.Title, entry.Artist, entry.Type, entry.SourceFormat).ShouldBe(("Renamed", "Someone", LibraryItemType.Technique, "musicxml"));
        entry.Tags.ShouldBe(["funk", "Groove"]);

        var again = await OpenAsync();
        again.ExistingItem.ShouldBe(_added[0]);
        again.ExistingText.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task A_section_is_previewed_on_its_own_and_discard_closes()
    {
        var page = await OpenAsync();
        page.Preview!.Measures.Count.ShouldBe(2);
        page.SelectSectionCommand.Execute(page.Sections[1]);
        page.Preview!.Measures.Count.ShouldBe(1);
        page.Preview.Sections.ShouldBe([new Section("Verse", 0, 0)]);
        page.SelectSectionCommand.Execute(page.Sections[1]); // again: back to the start
        page.Preview!.Measures.Count.ShouldBe(2);

        page.DiscardCommand.Execute(null);
        (_closed, _added.Count).ShouldBe((1, 0));
    }

    [Fact]
    public void Trim_keeps_the_tempo_in_force_and_drops_jumps()
    {
        var song = new Song
        {
            Metadata = new SongMetadata("T"),
            InitialTempoBpm = 100,
            Measures =
            [
                new Measure { TempoMarks = [new TempoMark(0, 120)] },
                new Measure { Jump = Jump.DaCapo },
                new Measure(),
            ],
            Sections = [new Section("A", 0, 1), new Section("B", 2, 2)],
        };
        var part = ImportService.Trim(song, 1, 1);
        part.InitialTempoBpm.ShouldBe(120);
        part.Measures.Single().Jump.ShouldBe(Jump.None);
        part.Sections.ShouldBe([new Section("A", 0, 0)]);
    }

    [Fact]
    public async Task Choices_are_remembered_when_the_song_is_used_not_when_it_is_discarded()
    {
        var first = await OpenAsync();
        first.Sounds[0].Choice = first.VoiceChoices.First(c => c.Sound?.Instrument == DrumInstrument.Tom1);
        first.DiscardCommand.Execute(null);
        (await OpenAsync()).Sounds[0].IsOpen.ShouldBeTrue(); // discarded: nothing remembered

        var second = await OpenAsync();
        second.Sounds[0].Choice = second.VoiceChoices.First(c => c.Sound?.Instrument == DrumInstrument.Tom1);
        await second.PractiseCommand.ExecuteAsync(null);

        var third = await OpenAsync();
        third.Sounds[0].Choice!.Sound!.Instrument.ShouldBe(DrumInstrument.Tom1);
        third.Sounds[0].Origin.ShouldBe("remembered");
        third.Sounds[0].IsChosen.ShouldBeFalse();
        third.AddCommand.CanExecute(null).ShouldBeTrue();
        third.HasRemembered.ShouldBeTrue();

        await third.ForgetChoicesCommand.ExecuteAsync(null);
        third.Sounds[0].IsOpen.ShouldBeTrue();
        third.HasRemembered.ShouldBeFalse();
        (await _import.RememberedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task No_sound_notes_are_not_remembered()
    {
        await _import.RememberAsync(new Dictionary<int, Notation.Import.DrumSound?> { [69] = null, [-1] = null });
        (await _import.RememberedAsync()).Keys.ShouldBe([69]);
    }

    [Fact]
    public async Task A_changed_file_updates_its_item_with_the_items_metadata()
    {
        // #121: the review of a changed watch-folder file shows the item's title, type and tags, and Update item keeps the item.
        var id = await _library.AddAsync(new Song { Metadata = new SongMetadata("My Groove") { Tags = ["Funk"] }, Measures = [new Measure(), new Measure(), new Measure()] },
            LibraryItemType.Technique);
        var item = (await _library.FindAsync(id))!;
        var page = new ImportPageViewModel(new CommandRegistry(), _import, null, () => _closed++, (_, _, _) => { },
            added => { _added.Add(added); return Task.CompletedTask; });
        page.Load(await _import.OpenAsync(Fixture), new UpdateTarget(item, 3));

        page.IsUpdate.ShouldBeTrue();
        (page.SongTitle, page.Type, page.Tags).ShouldBe(("My Groove", LibraryItemType.Technique, "Funk"));
        page.UpdateItemCommand.CanExecute(null).ShouldBeFalse(); // the conga is still open
        page.Sounds[0].Choice = page.VoiceChoices[^1];
        page.BarsChangedText.ShouldContain("3 → 2");

        await page.UpdateItemCommand.ExecuteAsync(null);
        _added.ShouldBe([id]);
        var entry = (await _library.FindAsync(id))!;
        (entry.Title, entry.Type, entry.SourceFormat).ShouldBe(("My Groove", LibraryItemType.Technique, "musicxml"));
        (await _library.LoadAsync(id))!.Measures.Count.ShouldBe(2);
        (await _library.ListAsync()).Count.ShouldBe(1);
    }
}
