using System.ComponentModel;
using System.Text.Json;
using Drumpilot.Core.Content;
using Drumpilot.Core.Practice;
using Drumpilot.Data;
using Drumpilot.DevBridge;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Drumpilot.Mcp;

/// <summary>
/// Where the product tools find the user's library (#69). The data folder is the server's <c>DRUMPILOT_DATA_DIR</c> when set, else
/// the test profile of a dev app this server started (so development never touches the real library), else the user's own
/// (%LOCALAPPDATA%\Drumpilot). Reads open the database read-only and work while the app is closed; writes go to the running app.
/// </summary>
public sealed class ProductData
{
    private readonly Func<string> _dataDirectory;
    private readonly Func<bool> _checksSwitch;

    // #195: the player's library only while they switched the assistant on; the clean test profile of a dev build this server started
    // is a throwaway and needs no switch.
    public ProductData(AppController app)
    {
        // #218, #223: the player's folder where it is now; only the app moves the data of the old name, a reader never does.
        _dataDirectory = () => Environment.GetEnvironmentVariable("DRUMPILOT_DATA_DIR") is { Length: > 0 } custom ? custom
            : app.ProfileDirectory ?? DataFolder.Find(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).Folder;
        _checksSwitch = () => app.ProfileDirectory is null;
    }

    /// <summary>A fixed data folder (tests); <paramref name="checksSwitch"/>: the player's switch applies, as for their own library.</summary>
    public ProductData(string dataDirectory, bool checksSwitch = false)
    {
        _dataDirectory = () => dataDirectory;
        _checksSwitch = () => checksSwitch;
    }

    public string DataDirectory => _dataDirectory();

    /// <summary>Throws the switched-off message unless the player let an assistant use Drumpilot (#195).</summary>
    private string AllowedDirectory()
    {
        var directory = DataDirectory;
        return !_checksSwitch() || ProductBridge.IsEnabled(directory) ? directory : throw new McpException(ProductBridge.SwitchedOff);
    }

    public string ReadOnlyDatabase
    {
        get
        {
            var path = DataFolder.DatabaseIn(AllowedDirectory()); // the old name until the app has moved it (#223)
            return File.Exists(path) ? DrumpilotDb.ReadOnly(path)
                : throw new McpException($"There is no Drumpilot library in {DataDirectory}: start Drumpilot once.");
        }
    }

    public LibraryRepository Library => new(ReadOnlyDatabase);
    public CourseRepository Courses => new(ReadOnlyDatabase);
    public BookRepository Books => new(ReadOnlyDatabase);
    public HistoryRepository History => new(ReadOnlyDatabase);

    /// <summary>Calls the running app of this data folder (a write).</summary>
    public async Task<JsonElement> CallAppAsync(string method, object? parameters, CancellationToken ct)
    {
        try
        {
            return await new BridgeClient(ProductBridge.PipeName(AllowedDirectory())).CallAsync(method, parameters, TimeSpan.FromSeconds(2), ct);
        }
        catch (BridgeUnavailableException e)
        {
            throw new McpException($"Drumpilot is not running for the library in {DataDirectory}: start it to make changes.", e);
        }
        catch (BridgeErrorException e)
        {
            throw new McpException(e.Message, e);
        }
    }
}

/// <summary>
/// The product tool set (#69): what an assistant may read about the player's library, courses and practice, and the few changes it may
/// make (tags, a new exercise, a book import the player confirms). Same server as the dev tools (#71).
/// </summary>
[McpServerToolType]
public sealed class ProductTools(ProductData data)
{
    private static readonly JsonSerializerOptions Indented = new(BridgeProtocol.JsonOptions)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Json(object value) => JsonSerializer.Serialize(value, Indented);

    private static object Row(LibraryEntry e) => new
    {
        e.Id,
        e.Title,
        e.Artist,
        Type = e.Type.ToString(),
        e.Tags,
        GoalBpm = e.GoalTempo,
        e.BestCleanBpm,
        BestGrade = e.BestGrade?.ToString(),
        LastPractised = e.Practice?.LastPractisedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        LastAccuracy = e.Practice?.LastAccuracy is { } a ? Math.Round(a * 100) : (double?)null,
        LastDifficulty = e.Practice?.LastDifficulty,
        Runs = e.Practice?.Runs ?? 0,
        DaysPractised = e.Practice?.Days ?? 0,
        FromBook = e.BookKey,
    };

    [McpServerTool(Name = "library_list", ReadOnly = true), Description("The player's Drumpilot library: songs and technique exercises with tags, goal tempo, best clean tempo, best Perform grade (F–S), last practised, last accuracy (%) and how often they were practised. Exercises of course books are left out unless asked for.")]
    public string LibraryList(
        [Description("'Song' or 'Technique'; empty for both.")] string? type = null,
        [Description("Only items with this tag (case does not matter).")] string? tag = null,
        [Description("Only items whose title, artist or tags contain this text.")] string? search = null,
        [Description("Also list the exercises of course books (the starter courses and imported books).")] bool includeCourseExercises = false)
    {
        var items = data.Library.List()
            .Where(e => includeCourseExercises || !e.IsBundled)
            .Where(e => string.IsNullOrEmpty(type) || e.Type.ToString().Equals(type, StringComparison.OrdinalIgnoreCase))
            .Where(e => string.IsNullOrEmpty(tag) || e.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            .Where(e => string.IsNullOrEmpty(search) || e.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                        || (e.Artist?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                        || e.Tags.Any(t => t.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .Select(Row).ToList();
        return Json(new { DataFolder = data.DataDirectory, Count = items.Count, Items = items });
    }

    [McpServerTool(Name = "library_item", ReadOnly = true), Description("One library item in detail: its practice values, pass rule, description, sections, the instruments it uses, and its notes as step-grid text per bar (one line per instrument; x note, X accent, g ghost, f flam, d drag, z buzz, o open hi-hat, c cross-stick, b bell, - rest; a space after every beat), the same format exercise_create takes. Long songs show the first bars.")]
    public string LibraryItem(
        [Description("The item's id from library_list.")] int itemId,
        [Description("How many bars to show as grids (default 16).")] int bars = 16)
    {
        var library = data.Library;
        var entry = library.Find(itemId) ?? throw new McpException($"There is no library item {itemId}.");
        var song = library.Load(itemId)!;
        var courses = data.Courses.List().Where(c => c.Steps.Any(s => s.ItemId == itemId)).Select(c => c.Name).ToList();
        return Json(new
        {
            Item = Row(entry),
            PassRule = entry.Type == LibraryItemType.Technique ? new { entry.PassRule.Runs, MinAccuracy = entry.PassRule.MinAccuracy * 100, entry.PassRule.MaxMissed } : null,
            Strictness = entry.Strictness?.ToString() ?? "by type",
            song.Metadata.Description,
            TempoBpm = song.InitialTempoBpm,
            Bars = song.Measures.Count,
            TimeSignatures = song.Measures.Select(m => m.TimeSignature.ToString()).Distinct(),
            Sections = song.Sections.Select(s => new { s.Name, FirstBar = s.FirstMeasure + 1, LastBar = s.LastMeasure + 1 }),
            Instruments = song.Measures.SelectMany(m => m.Notes).GroupBy(n => n.Instrument).OrderBy(g => g.Key).ToDictionary(g => g.Key.ToString(), g => g.Count()),
            InCourses = courses,
            Grid = song.Measures.Take(Math.Max(0, bars)).Select((m, i) => new { Bar = i + 1, Lines = DrumGrid.Write(m) ?? ["(not on a 4/4 step grid)"] }),
        });
    }

    [McpServerTool(Name = "library_tags", ReadOnly = true), Description("The tags of the library with how many items carry each, most used first.")]
    public string LibraryTags() => Json(data.Library.List().Where(e => !e.IsBundled).SelectMany(e => e.Tags)
        .GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => new { Tag = g.Key, Items = g.Count() }));

    [McpServerTool(Name = "courses_list", ReadOnly = true), Description("The courses by book (the built-in starter book, imported books, the player's own): each course's path of exercises with its state (Done = passed with an A or better in Perform at the goal tempo, Current = the next to pass, Locked), goal tempo, best clean tempo and best grade.")]
    public string CoursesList()
    {
        var entries = data.Library.List().ToDictionary(e => e.Id);
        var books = data.Books.List();
        return Json(data.Courses.List().GroupBy(c => c.BookId).Select(g => new
        {
            Book = books.FirstOrDefault(b => b.Id == g.Key) is { } book ? new { book.Name, book.Version, book.IsBuiltIn } : null,
            Courses = g.Select(c =>
            {
                var states = CoursePath.States([.. c.Steps.Select(s => (entries.GetValueOrDefault(s.ItemId)?.BestGrade, s.UnlockedManually))]);
                return new
                {
                    c.Id,
                    c.Name,
                    c.Description,
                    Done = states.Count(s => s == StepState.Done),
                    Steps = c.Steps.Select((s, i) => entries.GetValueOrDefault(s.ItemId) is { } e
                        ? new { e.Id, e.Title, State = states[i].ToString(), GoalBpm = e.GoalTempo, e.BestCleanBpm, BestGrade = e.BestGrade?.ToString() }
                        : null).Where(s => s is not null),
                };
            }),
        }));
    }

    [McpServerTool(Name = "practice_history", ReadOnly = true), Description("The stored practice runs, newest first: when, what, Practice or Perform, tempo, difficulty, played to the end or stopped, accuracy (%), Perfect / Early / Late / Missed / Wrong counts, mean timing offset (ms, negative = early) and spread, and the Perform grade.")]
    public string PracticeHistory(
        [Description("Runs of the last this many days (default 30).")] int days = 30,
        [Description("Only the runs of this library item.")] int? itemId = null,
        [Description("At most this many runs (default 50).")] int limit = 50)
    {
        var since = DateTimeOffset.Now.AddDays(-Math.Max(1, days));
        var runs = data.History.Runs(itemId).Where(r => r.EndedAt >= since).OrderByDescending(r => r.EndedAt).Take(Math.Clamp(limit, 1, 500)).ToList();
        return Json(new
        {
            Count = runs.Count,
            Runs = runs.Select(r => new
            {
                Ended = r.EndedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                Minutes = Math.Round((r.EndedAt - r.StartedAt).TotalMinutes, 1),
                ItemId = r.LibraryItemId,
                r.Title,
                Mode = r.Mode.ToString(),
                r.Bpm,
                r.Difficulty,
                r.Completed,
                Accuracy = r.Accuracy is { } a ? Math.Round(a * 100, 1) : (double?)null,
                r.Perfect, r.Early, r.Late, r.Missed, r.Wrong,
                MeanOffsetMs = r.MeanOffsetMs is { } m ? Math.Round(m, 1) : (double?)null,
                SpreadMs = r.SpreadMs is { } s ? Math.Round(s, 1) : (double?)null,
                Grade = r.Grade?.ToString(),
            }),
        });
    }

    [McpServerTool(Name = "practice_days", ReadOnly = true), Description("Practice time per day of the last days, the total, the current streak of days in a row, and the items practised most in that time.")]
    public string PracticeDays([Description("How many days back (default 14).")] int days = 14)
    {
        var history = data.History;
        var from = DateOnly.FromDateTime(DateTime.Today).AddDays(-Math.Max(1, days) + 1);
        var sessions = history.Sessions().Where(s => s.Day >= from).OrderBy(s => s.Day).ToList();
        var practised = history.Sessions().Select(s => s.Day).ToHashSet();
        // Days in a row up to today, or up to yesterday while today has no practice yet.
        var today = DateOnly.FromDateTime(DateTime.Today);
        var streak = 0;
        for (var day = practised.Contains(today) ? today : today.AddDays(-1); practised.Contains(day); day = day.AddDays(-1))
            streak++;
        var since = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue));
        var top = history.Runs().Where(r => r.EndedAt >= since).GroupBy(r => r.Title)
            .Select(g => new { Title = g.Key, Runs = g.Count(), Minutes = Math.Round(g.Sum(r => (r.EndedAt - r.StartedAt).TotalMinutes), 1) })
            .OrderByDescending(x => x.Minutes).Take(10);
        return Json(new
        {
            Days = sessions.Select(s => new { Day = s.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Minutes = Math.Round(s.PracticeSeconds / 60, 1) }),
            TotalMinutes = Math.Round(sessions.Sum(s => s.PracticeSeconds) / 60, 1),
            StreakDays = streak,
            MostPractised = top,
        });
    }

    [McpServerTool(Name = "practice_weak_spots", ReadOnly = true), Description("Where the player loses notes (#70), from the hits of the stored runs: per instrument the share of Perfect notes, early, late, missed and wrong hits and the mean timing with its tendency (rushes = early by 8 ms or more, drags = late), worst first; the same per tempo band (only with 20 notes or more), to find what goes wrong at fast or slow tempi; and the items with the lowest last accuracy.")]
    public string PracticeWeakSpots([Description("Hits of the last this many days (default 30).")] int days = 30)
    {
        var report = WeakSpots.Since(data.ReadOnlyDatabase, DateTimeOffset.Now.AddDays(-Math.Max(1, days)));
        var weakest = data.Library.List().Where(e => e.Practice is { Runs: >= 2, LastAccuracy: not null })
            .OrderBy(e => e.Practice!.LastAccuracy).Take(5).Select(Row);
        return Json(new
        {
            Days = days,
            report.Runs,
            report.Notes,
            Instruments = report.Instruments.Select(s => new
            {
                Instrument = s.Instrument.ToString(), s.Notes, PerfectPercent = Math.Round(s.PerfectShare * 100, 1), s.Early, s.Late, s.Missed, s.Wrong,
                s.MeanOffsetMs, s.Tendency,
            }),
            ByTempo = report.ByTempo.Select(s => new
            {
                s.Band, Instrument = s.Instrument.ToString(), s.Notes, PerfectPercent = Math.Round(s.PerfectShare * 100, 1), s.MeanOffsetMs,
            }),
            WeakestItems = weakest,
        });
    }

    [McpServerTool(Name = "course_create"), Description("Add a practice routine as a course in 'My courses' (needs Drumpilot running): its exercises in order, each an existing library item ({\"itemId\": 12}) or a new technique exercise ({\"title\", \"bpmGoal\", \"grid\", \"description\"}, the grid as for exercise_create). The first exercise is open, each further one unlocks when the one before is passed with an A in Perform. Everything is checked before anything is added.")]
    public async Task<string> CourseCreate(
        [Description("The course's name, e.g. 'Snare control at speed'.")] string name,
        [Description("The exercises in order.")] CourseStepInput[] steps,
        [Description("What the routine is for, how long it takes and what to look out for.")] string? description = null,
        CancellationToken ct = default)
    {
        foreach (var (step, i) in steps.Select((s, i) => (s, i + 1)).Where(s => s.s.ItemId is null))
        {
            try
            {
                DrumGrid.ParseBars(step.Grid ?? throw new ArgumentException("it has neither an itemId nor a grid."));
            }
            catch (ArgumentException e)
            {
                throw new McpException($"Step {i}: {e.Message}", e);
            }
        }
        return Json(await data.CallAppAsync(ProductMethods.CreateCourse, new { name, description, steps }, ct));
    }

    [McpServerTool(Name = "import_review_read", ReadOnly = true), Description("Read the song in Drumpilot's open import review (#128; needs Drumpilot running with a file opened in Import file…), up to 32 bars at a time: title, track, bar count, the bar the song will start at, sections, and per bar its time signature, ticks per beat, its notes (offset in ticks from the bar's start, instrument, zone, dynamic, articulation) and a step-grid view. Bars are numbered as in the file (1-based). Read long songs in chunks.")]
    public async Task<string> ImportReviewRead(
        [Description("First bar to read (1-based, default 1).")] int fromBar = 1,
        [Description("Last bar to read (at most 32 bars per call; default fromBar + 15).")] int? toBar = null,
        CancellationToken ct = default) =>
        Json(await data.CallAppAsync(ProductMethods.ImportRead, new { fromBar, toBar }, ct));

    [McpServerTool(Name = "import_suggest"), Description("Suggest cleanups for the song in the open import review (#128): each points at a note (bar, offset, instrument as import_review_read gives them) and says what it should become: 'to' another instrument, 'articulation' another articulation (None, Open, …), or 'remove'; with a short reason and a confidence 0–1. Below 0.5 it is only a flag for the player to check. The review highlights the notes and lists the suggestions; the player accepts or rejects each one. Typical tab artifacts: HiHatPedal written where hand hi-hats are meant (consistent subdivisions between hi-hat notes), three or more crash-family cymbals at once, an open hi-hat that is a closed one; crash + ride together may be intended (flag only).")]
    public async Task<string> ImportSuggest(
        [Description("The suggestions.")] ImportSuggestionInput[] suggestions,
        CancellationToken ct = default) =>
        Json(await data.CallAppAsync(ProductMethods.ImportSuggest, new { suggestions }, ct));

    [McpServerTool(Name = "library_set_tags"), Description("Replace the tags of a library item (needs Drumpilot running). Case does not matter: a tag the library already has keeps its spelling.")]
    public async Task<string> LibrarySetTags(
        [Description("The item's id from library_list.")] int itemId,
        [Description("The new tags; an empty list removes them all.")] string[] tags,
        CancellationToken ct = default) =>
        Json(await data.CallAppAsync(ProductMethods.SetTags, new { itemId, tags }, ct));

    [McpServerTool(Name = "exercise_create"), Description("Add a technique exercise to the library (needs Drumpilot running), written as a 4/4 step grid: one line per instrument 'Name: steps', bars separated by '|', all bars with the same number of steps (16 = 16ths, 12 = 8th triplets, 24, 32). Symbols: x note, X accent, g ghost, f flam, F accented flam, d drag, z buzz, o open hi-hat, c cross-stick, b ride bell, - rest; spaces are ignored. Instruments: HiHat, HiHatPedal, Snare, Kick, Kick2 (left foot), Tom1–Tom4, FloorTom, Crash1, Crash2, Ride, China, Splash, Cowbell. An optional 'Sticking: R-L-…' line. Example: 'HiHat: x-x-x-x-x-x-x-x-\\nSnare: ----x-------x---\\nKick: x-------x-x-----'. The exercise is written at its goal tempo; practice starts at 60 BPM and climbs.")]
    public async Task<string> ExerciseCreate(
        [Description("The exercise's title.")] string title,
        [Description("The tempo to reach (BPM, 20–400); Perform plays at it.")] double bpmGoal,
        [Description("The notes as step-grid text (see the tool description).")] string grid,
        [Description("What it trains and what to look out for (shown with the exercise).")] string? description = null,
        [Description("Tags, e.g. ['Warm-up', 'Snare'].")] string[]? tags = null,
        [Description("Pass rule: clean runs in a row (default 3).")] int? passRuns = null,
        [Description("Pass rule: minimum accuracy in % (default 90).")] double? passAccuracy = null,
        [Description("Pass rule: most missed notes (default 0).")] int? passMaxMissed = null,
        CancellationToken ct = default)
    {
        try
        {
            DrumGrid.ParseBars(grid); // a mistake in the grid is said here, with the line it is in
        }
        catch (ArgumentException e)
        {
            throw new McpException($"The grid is not valid: {e.Message}", e);
        }
        return Json(await data.CallAppAsync(ProductMethods.CreateExercise,
            new { title, bpmGoal, grid, description, tags = tags ?? [], passRuns, passAccuracy, passMaxMissed }, ct));
    }

    [McpServerTool(Name = "book_import"), Description("Import a course book (.dpbook file, or .dtbook from before, docs/book-format.md) into Drumpilot (needs it running): the Courses page opens and Drumpilot shows the player what the book holds and asks before anything is added; a newer version of a book they have updates it. Returns once the question is shown.")]
    public async Task<string> BookImport(
        [Description("The book file's full path.")] string path,
        CancellationToken ct = default) =>
        Json(await data.CallAppAsync(ProductMethods.ImportBook, new { path = Path.GetFullPath(path) }, ct));
}
