using System.Text.Json;
using Drumpilot.Core.Content;
using Drumpilot.Core.Music;
using Drumpilot.Data;
using Drumpilot.Mcp;
using Microsoft.Data.Sqlite;

namespace Drumpilot.DevBridge.Tests;

/// <summary>#69: the product tools read a library read-only, and their writes go to the app of the same data folder.</summary>
public sealed class ProductToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly ProductTools _tools;
    private readonly int _groove;

    public ProductToolsTests()
    {
        var db = Path.Combine(_dir, DrumpilotDb.FileName);
        DrumpilotDb.Migrate(db);
        var library = new LibraryRepository(db);
        _groove = library.Add(new Song
        {
            Metadata = new SongMetadata("Rock groove") { Tags = ["Rock"], Description = "Steady hi-hat" },
            InitialTempoBpm = 100,
            Measures = [SampleSongs.Groove()],
        }, LibraryItemType.Technique, bpmGoal: 100);
        var exercise = StarterLibrary.Courses[0].Exercises[0];
        var bundled = library.Add(exercise.Song, LibraryItemType.Technique, exercise.BpmGoal, bundled: true, bookKey: StarterLibrary.BookKey);
        var courses = new CourseRepository(db);
        var course = courses.Create("Basics");
        courses.Add(course, bundled);
        courses.Add(course, _groove);
        _tools = new ProductTools(new ProductData(_dir));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static readonly string[] Funk = ["Funk"];

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void The_library_is_listed_without_the_course_exercises_unless_asked()
    {
        var list = Parse(_tools.LibraryList());
        list.GetProperty("dataFolder").GetString().ShouldBe(_dir);
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ShouldBe(["Rock groove"]);
        Parse(_tools.LibraryList(includeCourseExercises: true)).GetProperty("count").GetInt32().ShouldBe(2);
        Parse(_tools.LibraryList(tag: "rock")).GetProperty("count").GetInt32().ShouldBe(1);
        Parse(_tools.LibraryList(type: "Song")).GetProperty("count").GetInt32().ShouldBe(0);
        Parse(_tools.LibraryTags()).EnumerateArray().Single().GetProperty("tag").GetString().ShouldBe("Rock");
    }

    [Fact]
    public void An_item_shows_its_notes_as_grid_text_and_its_courses()
    {
        var item = Parse(_tools.LibraryItem(_groove));
        item.GetProperty("description").GetString().ShouldBe("Steady hi-hat");
        item.GetProperty("inCourses").EnumerateArray().Single().GetString().ShouldBe("Basics");
        var lines = item.GetProperty("grid")[0].GetProperty("lines").EnumerateArray().Select(l => l.GetString()!).ToList();
        lines.ShouldContain(l => l.StartsWith("Snare: ", StringComparison.Ordinal));
        DrumGrid.ParseBars(string.Join('\n', lines)).Single().Notes.Count.ShouldBe(SampleSongs.Groove().Notes.Count);
        Should.Throw<ModelContextProtocol.McpException>(() => _tools.LibraryItem(999)).Message.ShouldContain("no library item 999");
    }

    [Fact]
    public void Courses_show_the_state_of_their_steps_and_history_reads_empty()
    {
        var course = Parse(_tools.CoursesList())[0].GetProperty("courses")[0];
        course.GetProperty("name").GetString().ShouldBe("Basics");
        course.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("state").GetString()).ShouldBe(["Current", "Locked"]);
        Parse(_tools.PracticeHistory()).GetProperty("count").GetInt32().ShouldBe(0);
        Parse(_tools.PracticeDays()).GetProperty("streakDays").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Writes_need_the_running_app_of_the_same_library()
    {
        var error = await Should.ThrowAsync<ModelContextProtocol.McpException>(() => _tools.LibrarySetTags(_groove, ["Funk"], TestContext.Current.CancellationToken));
        error.Message.ShouldContain("Drumpilot is not running");

        // An app on this data folder answers on its own pipe.
        BridgeRequest? received = null;
        await using var app = new BridgeServer((request, _) =>
        {
            received = request;
            return Task.FromResult(BridgeProtocol.ToElement(new { ItemId = _groove, Tags = Funk }));
        }, ProductBridge.PipeName(_dir));
        var result = Parse(await _tools.LibrarySetTags(_groove, ["Funk"], TestContext.Current.CancellationToken));
        result.GetProperty("tags")[0].GetString().ShouldBe("Funk");
        received!.Method.ShouldBe(ProductMethods.SetTags);
        received.Params!.Value.GetProperty("itemId").GetInt32().ShouldBe(_groove);
    }

    [Fact]
    public async Task A_grid_mistake_is_said_before_the_app_is_asked() =>
        (await Should.ThrowAsync<ModelContextProtocol.McpException>(() => _tools.ExerciseCreate("X", 90, "Bongo: x---", ct: TestContext.Current.CancellationToken)))
            .Message.ShouldContain("\"Bongo\" is not an instrument");

    [Fact]
    public async Task The_coach_reads_the_weak_spots_and_sends_a_routine_to_the_app()
    {
        // #70: no runs yet, so no spots; a routine goes to the app as its steps, a broken grid is said first.
        var spots = Parse(_tools.PracticeWeakSpots());
        (spots.GetProperty("runs").GetInt32(), spots.GetProperty("instruments").GetArrayLength()).ShouldBe((0, 0));

        (await Should.ThrowAsync<ModelContextProtocol.McpException>(() => _tools.CourseCreate("Routine",
                [new CourseStepInput(Title: "Fast singles", BpmGoal: 120, Grid: "Snare: x-x-q")], ct: TestContext.Current.CancellationToken)))
            .Message.ShouldContain("Step 1: 'q' in the Snare line");

        BridgeRequest? received = null;
        await using var app = new BridgeServer((request, _) =>
        {
            received = request;
            return Task.FromResult(BridgeProtocol.ToElement(new { CourseId = 7 }));
        }, ProductBridge.PipeName(_dir));
        await _tools.CourseCreate("Routine", [new CourseStepInput(ItemId: _groove), new CourseStepInput(Title: "Fast singles", BpmGoal: 120,
            Grid: "Snare: xxxxxxxxxxxxxxxx")], "Ten minutes", TestContext.Current.CancellationToken);
        received!.Method.ShouldBe(ProductMethods.CreateCourse);
        var steps = received.Params!.Value.GetProperty("steps");
        steps[0].GetProperty("itemId").GetInt32().ShouldBe(_groove);
        steps[0].TryGetProperty("grid", out _).ShouldBeFalse();
        steps[1].GetProperty("bpmGoal").GetDouble().ShouldBe(120);
    }

    [Fact]
    public void The_coach_prompt_names_the_wish_and_the_tools() =>
        CoachPrompt.PracticeCoach("my snare rushes", 10).ShouldSatisfyAllConditions(
            p => p.ShouldContain("my snare rushes"), p => p.ShouldContain("about 10 minutes"),
            p => p.ShouldContain("practice_weak_spots"), p => p.ShouldContain("course_create"));

    [Fact]
    public async Task The_players_library_needs_the_assistant_switched_on() // #195
    {
        var tools = new ProductTools(new ProductData(_dir, checksSwitch: true));
        Should.Throw<ModelContextProtocol.McpException>(() => tools.LibraryList()).Message.ShouldBe(ProductBridge.SwitchedOff); // no settings yet
        (await Should.ThrowAsync<ModelContextProtocol.McpException>(() => tools.LibrarySetTags(_groove, Funk, TestContext.Current.CancellationToken)))
            .Message.ShouldBe(ProductBridge.SwitchedOff); // writes too, before the app is asked

        var settings = Path.Combine(_dir, ProductBridge.SettingsFile);
        File.WriteAllText(settings, """{ "theme": "Dark", "assistantEnabled": false }""");
        ProductBridge.IsEnabled(_dir).ShouldBeFalse();
        File.WriteAllText(settings, """{ "theme": "Dark", "assistantEnabled": true }""", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        ProductBridge.IsEnabled(_dir).ShouldBeTrue(); // a BOM is fine
        Parse(tools.LibraryList()).GetProperty("count").GetInt32().ShouldBe(1);
        File.WriteAllText(settings, "{ broken");
        ProductBridge.IsEnabled(_dir).ShouldBeFalse();
    }

    [Fact]
    public void The_pipe_belongs_to_the_data_folder() =>
        ProductBridge.PipeName(@"C:\Users\me\AppData\Local\Drumpilot\").ShouldBe(ProductBridge.PipeName(@"c:\users\ME\AppData\Local\Drumpilot"));
}
