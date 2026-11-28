using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data.Tests;

/// <summary>#16: the library table in a temporary SQLite file, created through the migrations like in the app.</summary>
public sealed class LibraryRepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly MutableClock _clock = new(new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero));

    private string DbPath => Path.Combine(_dir, "data", DrumpilotDb.FileName);

    public LibraryRepositoryTests() => DrumpilotDb.Migrate(DbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools(); // release the file before deleting it
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private LibraryRepository Repository => new(DbPath, _clock);

    private static Song Groove(string title = "Rock Groove") => new()
    {
        Metadata = new SongMetadata(title, "Me") { Tags = ["Rock", "Beginner"] },
        InitialTempoBpm = 96,
        Measures = [SampleSongs.Groove()],
    };

    [Fact]
    public void A_read_only_library_reads_but_never_writes()
    {
        // #69: the MCP server's read tools open the user's database like this.
        var id = Repository.Add(Groove(), LibraryItemType.Song);
        var readOnly = new LibraryRepository(DrumpilotDb.ReadOnly(DbPath));
        readOnly.Find(id)!.Title.ShouldBe("Rock Groove");
        readOnly.List().Count.ShouldBe(1);
        Should.Throw<DbUpdateException>(() => readOnly.SetTags(id, ["Changed"])).InnerException.ShouldBeOfType<SqliteException>();
        Repository.Find(id)!.Tags.ShouldBe(["Rock", "Beginner"]);
    }

    [Fact]
    public void An_imported_item_keeps_its_file_and_is_found_by_its_hash()
    {
        // #32: the original file is stored, so it can be parsed again later; the same file is recognised by its hash.
        var data = new byte[] { 1, 2, 3, 4 };
        var id = Repository.Add(Groove(), LibraryItemType.Song, source: new ImportSource("groove.gp5", "gp5", data, "abc123"));
        Repository.FindBySourceHash("abc123").ShouldBe(id);
        Repository.FindBySourceHash("other").ShouldBeNull();
        Repository.Find(id)!.SourceFormat.ShouldBe("gp5");
        using var db = DrumpilotDb.Open(DbPath);
        var item = db.LibraryItems.Single(i => i.Id == id);
        item.SourceFileName.ShouldBe("groove.gp5");
        item.OriginalFile.ShouldBe(data);
    }

    [Fact]
    public void Update_item_replaces_song_and_file_but_keeps_the_item()
    {
        // #121: a changed file in a watch folder updates the item it was imported as; its id and goal (later its history) stay.
        var id = Repository.Add(Groove(), LibraryItemType.Technique, bpmGoal: 120, source: new ImportSource("groove.gp5", "gp5", [1, 2], "old"));
        var created = Repository.Find(id)!.UpdatedAt;
        _clock.Now = _clock.Now.AddDays(1);
        Repository.ReplaceImport(id, Groove("Rock Groove v2") with { Measures = [SampleSongs.Groove(), SampleSongs.Groove()] }, LibraryItemType.Technique,
            new ImportSource("groove.gp5", "gp5", [3, 4], "new")).ShouldBeTrue();

        var entry = Repository.Find(id)!;
        (entry.Title, entry.BpmGoal, entry.Type).ShouldBe(("Rock Groove v2", 120.0, LibraryItemType.Technique));
        entry.UpdatedAt.ShouldBeGreaterThan(created);
        Repository.Load(id)!.Measures.Count.ShouldBe(2);
        Repository.FindBySourceHash("new").ShouldBe(id);
        Repository.FindBySourceHash("old").ShouldBeNull();
        Repository.ReplaceImport(999, Groove(), LibraryItemType.Song, new ImportSource("x.gp5", "gp5", [1], "x")).ShouldBeFalse();
    }

    [Fact]
    public void A_technique_keeps_its_own_pass_rule_and_strictness()
    {
        // #52: null = the defaults (3 runs, 90 %, 0 missed; the practice type's strictness).
        var id = Repository.Add(Groove(), LibraryItemType.Technique, bpmGoal: 120);
        var entry = Repository.Find(id)!;
        (entry.PassRule, entry.Strictness, entry.GoalTempo).ShouldBe((Core.Practice.PassRule.Default, null, 120.0));
        Repository.SetPassRule(id, new Core.Practice.PassRule(5, 0.95, 1)).ShouldBeTrue();
        Repository.SetStrictness(id, Core.Judging.Strictness.Lenient).ShouldBeTrue();
        entry = Repository.Find(id)!;
        (entry.PassRule, entry.Strictness).ShouldBe((new Core.Practice.PassRule(5, 0.95, 1), Core.Judging.Strictness.Lenient));
        Repository.SetPassRule(id, null).ShouldBeTrue();
        Repository.SetStrictness(id, null).ShouldBeTrue();
        (Repository.Find(id)!.PassRule, Repository.Find(id)!.Strictness).ShouldBe((Core.Practice.PassRule.Default, null));
        Repository.SetPassRule(999, null).ShouldBeFalse();

        var song = Repository.Add(Groove(), LibraryItemType.Song);
        Repository.Find(song)!.GoalTempo.ShouldBe(Groove().InitialTempoBpm); // a song's goal is its original tempo
    }

    [Fact]
    public void An_exercise_cut_from_a_song_remembers_where_from()
    {
        // #55
        var song = Repository.Add(Groove(), LibraryItemType.Song);
        var exercise = Repository.Add(Groove(), LibraryItemType.Technique, 110, origin: new ExcerptOrigin(song, 4, 7));
        Repository.Find(exercise)!.Origin.ShouldBe(new ExcerptOrigin(song, 4, 7));
        Repository.Find(song)!.Origin.ShouldBeNull();
    }

    [Fact]
    public void The_best_clean_tempo_is_kept_and_reaches_the_goal()
    {
        // #53: only a faster tempo replaces it; it does not count as a change of the item.
        var id = Repository.Add(Groove(), LibraryItemType.Technique, bpmGoal: 100);
        var changed = Repository.Find(id)!.UpdatedAt;
        _clock.Now = _clock.Now.AddHours(1);
        Repository.RecordCleanTempo(id, 84).ShouldBeTrue();
        Repository.RecordCleanTempo(id, 80).ShouldBeFalse();
        Repository.Find(id)!.BestCleanBpm.ShouldBe(84);
        Repository.Find(id)!.GoalReached.ShouldBeFalse();
        Repository.RecordCleanTempo(id, 100).ShouldBeTrue();
        Repository.Find(id)!.GoalReached.ShouldBeTrue();
        Repository.Find(id)!.UpdatedAt.ShouldBe(changed);
        Repository.RecordCleanTempo(999, 100).ShouldBeFalse();
    }

    [Fact]
    public void The_best_perform_grade_is_kept()
    {
        // #40: a Perform run played to the end records its grade; only a better grade (or a better score of the same grade) replaces it.
        var id = Repository.Add(Groove(), LibraryItemType.Song);
        var changed = Repository.Find(id)!.UpdatedAt;
        _clock.Now = _clock.Now.AddHours(1);
        Repository.Find(id)!.BestGrade.ShouldBeNull();
        Repository.RecordPerform(id, Core.Judging.PerformGrade.B, 72).ShouldBeTrue();
        Repository.RecordPerform(id, Core.Judging.PerformGrade.C, 65).ShouldBeFalse();
        Repository.RecordPerform(id, Core.Judging.PerformGrade.B, 71).ShouldBeFalse();
        Repository.RecordPerform(id, Core.Judging.PerformGrade.B, 75).ShouldBeTrue();
        Repository.RecordPerform(id, Core.Judging.PerformGrade.A, 81).ShouldBeTrue();
        Repository.Find(id)!.BestGrade.ShouldBe(Core.Judging.PerformGrade.A);
        Repository.Find(id)!.UpdatedAt.ShouldBe(changed); // performing does not count as a change of the item
        Repository.RecordPerform(999, Core.Judging.PerformGrade.S, 100).ShouldBeFalse();
    }

    [Fact]
    public void Migrate_creates_the_database_and_its_folder_and_can_run_again()
    {
        File.Exists(DbPath).ShouldBeTrue();
        DrumpilotDb.Migrate(DbPath); // already up to date
        using var db = DrumpilotDb.Open(DbPath);
        db.Database.GetPendingMigrations().ShouldBeEmpty();
        db.Database.GetAppliedMigrations().ShouldContain(m => m.EndsWith("_InitialLibrary", StringComparison.Ordinal));
    }

    [Fact]
    public void A_saved_song_loads_back_unchanged()
    {
        var song = SampleSongs.AllSymbols();
        var id = Repository.Add(song, LibraryItemType.Technique, bpmGoal: 110);
        SongSerializer.ToJson(Repository.Load(id)!).ShouldBe(SongSerializer.ToJson(song));
        Repository.Load(id + 1).ShouldBeNull();
    }

    [Fact]
    public void The_list_shows_metadata_most_recent_first()
    {
        var first = Repository.Add(Groove("A"), LibraryItemType.Song);
        _clock.Now += TimeSpan.FromMinutes(5);
        var second = Repository.Add(Groove("B"), LibraryItemType.Technique, bpmGoal: 120);

        var list = Repository.List();
        list.Select(e => e.Id).ShouldBe([second, first]);
        list[1].ShouldSatisfyAllConditions(
            e => e.Title.ShouldBe("A"),
            e => e.Artist.ShouldBe("Me"),
            e => e.Tags.ShouldBe(["Rock", "Beginner"]),
            e => e.OriginalTempo.ShouldBe(96),  // songs remember their original tempo
            e => e.BpmGoal.ShouldBeNull());
        list[0].BpmGoal.ShouldBe(120);
        Repository.List(LibraryItemType.Song).Select(e => e.Id).ShouldBe([first]);
    }

    [Fact]
    public void Updating_replaces_the_song_and_moves_the_item_to_the_top()
    {
        var a = Repository.Add(Groove("A"), LibraryItemType.Song);
        _clock.Now += TimeSpan.FromMinutes(1);
        var b = Repository.Add(Groove("B"), LibraryItemType.Song);
        _clock.Now += TimeSpan.FromMinutes(1);

        Repository.Update(a, Groove("A2") with { InitialTempoBpm = 80 }).ShouldBeTrue();
        Repository.List().Select(e => (e.Id, e.Title)).ShouldBe([(a, "A2"), (b, "B")]);
        Repository.Load(a)!.InitialTempoBpm.ShouldBe(80);
        Repository.Update(999, Groove()).ShouldBeFalse();
    }

    [Fact]
    public void A_tag_keeps_the_spelling_it_was_first_typed_in()
    {
        // #161: Rock = rock. A new item's "rock" becomes the library's "Rock", on Add (import) and on SetTags.
        var first = Repository.Add(Groove() with { Metadata = new SongMetadata("A") { Tags = ["Rock"] } }, LibraryItemType.Song);
        var second = Repository.Add(Groove() with { Metadata = new SongMetadata("B") { Tags = ["ROCK", "fills"] } }, LibraryItemType.Song);
        Repository.Find(second)!.Tags.ShouldBe(["Rock", "fills"]);
        Repository.SetTags(first, ["rock", "Fills"]).ShouldBeTrue();
        Repository.Find(first)!.Tags.ShouldBe(["Rock", "fills"]); // Rock is the second item's too, fills only the other's spelling

        // A tag only this item has can change its spelling.
        Repository.SetTags(second, ["Rock", "Fills"]);
        Repository.SetTags(first, ["Rock"]);
        Repository.SetTags(second, ["Rock", "FILLS"]);
        Repository.Find(second)!.Tags.ShouldBe(["Rock", "FILLS"]);
    }

    [Fact]
    public void Type_and_tags_belong_to_the_library_and_survive_a_save_from_the_editor()
    {
        var id = Repository.Add(Groove(), LibraryItemType.Technique);
        Repository.SetType(id, LibraryItemType.Song).ShouldBeTrue();
        Repository.SetTags(id, [" Funk ", "Fills", "funk", ""]).ShouldBeTrue();
        Repository.Find(id)!.Tags.ShouldBe(["Funk", "Fills"]);
        Repository.Load(id)!.Metadata.Tags.ShouldBe(["Funk", "Fills"]); // also in the stored song

        // The editor saves its copy, which still has the old tags.
        Repository.Update(id, Groove("Renamed")).ShouldBeTrue();
        var entry = Repository.Find(id)!;
        entry.ShouldSatisfyAllConditions(
            e => e.Title.ShouldBe("Renamed"),
            e => e.Type.ShouldBe(LibraryItemType.Song),
            e => e.Tags.ShouldBe(["Funk", "Fills"]));
        Repository.Find(999).ShouldBeNull();
    }

    [Fact]
    public void Deleting_removes_the_item()
    {
        var id = Repository.Add(Groove(), LibraryItemType.Song);
        Repository.Delete(id).ShouldBeTrue();
        Repository.Delete(id).ShouldBeFalse();
        Repository.List().ShouldBeEmpty();
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
