using System.Text.Json;
using Avalonia.Threading;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Content;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;
using Drumpilot.Data;
using Drumpilot.DevBridge;

namespace Drumpilot.App.Services;

/// <summary>
/// The product bridge inside the app (#69, Debug and Release): the MCP server's write tools reach the running app here, so a change
/// goes through the library like one made in the app (the pages refresh, the writes are ordered). Read tools do not need it: they
/// read the database directly. The pipe belongs to the current Windows user and to this data folder (<see cref="ProductBridge"/>).
/// What an assistant may do: tag items, add an exercise, start a book import (which the user confirms in the app), add a course.
/// </summary>
public static class ProductBridgeHost
{
    private static BridgeServer? _server;

    public static void Start(MainWindowViewModel viewModel) =>
        _server ??= new BridgeServer((request, _) => HandleAsync(viewModel, request), ProductBridge.PipeName(AppPaths.DataDirectory));

    private static JsonElement Ok(object value) => BridgeProtocol.ToElement(value);

    private static Task<JsonElement> HandleAsync(MainWindowViewModel vm, BridgeRequest request) => request.Method switch
    {
        // #195: only what the player switched on in Settings → Library → AI assistant.
        not ProductMethods.Status when !ProductBridge.IsEnabled(AppPaths.DataDirectory) => throw new InvalidOperationException(ProductBridge.SwitchedOff),
        ProductMethods.Status => Task.FromResult(Ok(new { Version = AppInfo.FullVersion, AppInfo.BuildId, AppPaths.DataDirectory })),
        // On the UI thread: a library change refreshes the pages, and their refresh starts where the change was made.
        ProductMethods.SetTags => Dispatcher.UIThread.InvokeAsync(() => SetTagsAsync(vm.LibraryService, request)),
        ProductMethods.CreateExercise => Dispatcher.UIThread.InvokeAsync(() => CreateExerciseAsync(vm.LibraryService, request)),
        // #128: the open import review, read in bar chunks, and the assistant's cleanup suggestions for it.
        ProductMethods.ImportRead => Dispatcher.UIThread.InvokeAsync(() => ReadImport(vm, request)).GetTask(),
        ProductMethods.ImportSuggest => Dispatcher.UIThread.InvokeAsync(() => SuggestImport(vm, request)).GetTask(),
        ProductMethods.CreateCourse => Dispatcher.UIThread.InvokeAsync(() => CreateCourseAsync(vm.LibraryService, request)),
        // The import asks the user in the app (what the book holds, add / update / cancel): it is started, not awaited.
        ProductMethods.ImportBook => Dispatcher.UIThread.InvokeAsync(() =>
        {
            var path = Text(request, "path") ?? throw new ArgumentException("'path' is required.");
            if (!File.Exists(path))
                throw new FileNotFoundException($"{path} does not exist.");
            vm.NavigateTo(vm.Courses);
            _ = vm.Courses.ImportBookAsync(path);
            return Ok(new { Started = true, Note = "Drumpilot shows what the book holds and asks the user to add it." });
        }).GetTask(),
        _ => throw new ArgumentException($"Unknown method '{request.Method}'."),
    };

    private static async Task<JsonElement> SetTagsAsync(LibraryService library, BridgeRequest request)
    {
        var id = Number(request, "itemId") ?? throw new ArgumentException("'itemId' is required.");
        var tags = Strings(request, "tags");
        if (await library.FindAsync(id) is not { IsBundled: false })
            throw new ArgumentException($"There is no library item {id} (exercises of a book cannot be tagged).");
        await library.SetTagsAsync(id, tags);
        return Ok(new { ItemId = id, (await library.FindAsync(id))!.Tags });
    }

    /// <summary>A technique from grid text (<see cref="DrumGrid.ParseBars"/>) at its goal tempo, with an optional pass rule.</summary>
    private static async Task<JsonElement> CreateExerciseAsync(LibraryService library, BridgeRequest request)
    {
        var title = Text(request, "title") is { Length: > 0 } t ? t.Trim() : throw new ArgumentException("'title' is required.");
        var goal = Real(request, "bpmGoal") is { } bpm and >= 20 and <= 400 ? bpm : throw new ArgumentException("'bpmGoal' must be 20–400 BPM.");
        var song = Exercise(title, Text(request, "description"), Strings(request, "tags"), goal, Text(request, "grid") ?? throw new ArgumentException("'grid' is required."));
        var id = await library.AddAsync(song, LibraryItemType.Technique);
        await library.SetBpmGoalAsync(id, goal);
        var (runs, accuracy, missed) = (Number(request, "passRuns"), Real(request, "passAccuracy"), Number(request, "passMaxMissed"));
        if (runs is not null || accuracy is not null || missed is not null)
            await library.SetPassRuleAsync(id, new PassRule(runs ?? PassRule.Default.Runs, (accuracy ?? PassRule.Default.MinAccuracy * 100) / 100,
                missed ?? PassRule.Default.MaxMissed));
        var entry = (await library.FindAsync(id))!;
        return Ok(new { ItemId = id, entry.Title, Bars = song.Measures.Count, entry.BpmGoal, entry.Tags });
    }

    /// <summary>
    /// A routine as a course of the player's own (#70, the coach): its steps in order, each an item of the library (<c>itemId</c>) or a new
    /// exercise (<c>title</c>, <c>bpmGoal</c>, <c>grid</c>, <c>description</c>). Everything is checked before anything is added.
    /// </summary>
    private static async Task<JsonElement> CreateCourseAsync(LibraryService library, BridgeRequest request)
    {
        var name = Text(request, "name") is { Length: > 0 } n ? n.Trim() : throw new ArgumentException("'name' is required.");
        if (Param(request, "steps") is not { ValueKind: JsonValueKind.Array } steps || steps.GetArrayLength() == 0)
            throw new ArgumentException("'steps' must list at least one exercise.");
        var plan = new List<(int? ItemId, Song? Song, double Goal)>();
        foreach (var (step, i) in steps.EnumerateArray().Select((s, i) => (s, i + 1)))
        {
            string? Field(string field) => step.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (step.TryGetProperty("itemId", out var idValue) && idValue.ValueKind == JsonValueKind.Number)
            {
                var id = idValue.GetInt32();
                if (await library.FindAsync(id) is not { IsBundled: false })
                    throw new ArgumentException($"Step {i}: there is no library item {id} (a course book's exercises stay in their book).");
                plan.Add((id, null, 0));
                continue;
            }
            var goal = step.TryGetProperty("bpmGoal", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetDouble() : 0;
            if (goal is < 20 or > 400)
                throw new ArgumentException($"Step {i}: 'bpmGoal' must be 20–400 BPM.");
            try
            {
                plan.Add((null, Exercise(Field("title") ?? throw new ArgumentException("'title' is required."), Field("description"), [],
                    goal, Field("grid") ?? throw new ArgumentException("'grid' is required.")), goal));
            }
            catch (ArgumentException e)
            {
                throw new ArgumentException($"Step {i}: {e.Message}", e);
            }
        }
        var course = await library.CreateCourseAsync(name);
        if (Text(request, "description") is { Length: > 0 } description)
            await library.SetCourseDescriptionAsync(course, description);
        var added = new List<object>();
        foreach (var (itemId, song, goal) in plan)
        {
            var id = itemId ?? await library.AddAsync(song!, LibraryItemType.Technique);
            if (song is not null)
                await library.SetBpmGoalAsync(id, goal);
            await library.AddToCourseAsync(course, id);
            added.Add(new { ItemId = id, (await library.FindAsync(id))!.Title, New = song is not null });
        }
        return Ok(new { CourseId = course, Name = name, Steps = added });
    }

    /// <summary>The most bars one read of the import review returns (#128: long songs are read in chunks).</summary>
    public const int ImportChunk = 32;

    private static ImportPageViewModel OpenReview(MainWindowViewModel vm) =>
        vm.IsImportOpen && vm.Import.Converted is not null ? vm.Import
            : throw new InvalidOperationException("No import review is open in Drumpilot: open a file with Import file… (Ctrl+O) first.");

    private static JsonElement ReadImport(MainWindowViewModel vm, BridgeRequest request)
    {
        var review = OpenReview(vm);
        var song = review.Converted!;
        var from = Math.Clamp(Number(request, "fromBar") ?? 1, 1, song.Measures.Count);
        var to = Math.Clamp(Number(request, "toBar") ?? from + 15, from, Math.Min(song.Measures.Count, from + ImportChunk - 1));
        return Ok(new
        {
            review.Heading,
            Title = review.SongTitle,
            Track = review.SelectedTrack?.Name,
            Bars = song.Measures.Count,
            StartBar = (int)review.StartBar,
            TempoBpm = song.InitialTempoBpm,
            Sections = song.Sections.Select(s => new { s.Name, FirstBar = s.FirstMeasure + 1, LastBar = s.LastMeasure + 1 }),
            FromBar = from,
            ToBar = to,
            Measures = Enumerable.Range(from, to - from + 1).Select(bar =>
            {
                var measure = song.Measures[bar - 1];
                return new
                {
                    Bar = bar,
                    TimeSignature = measure.TimeSignature.ToString(),
                    TicksPerBeat = measure.TimeSignature.TicksPerBeat,
                    Grid = DrumGrid.Write(measure),
                    Notes = measure.Notes.Select(n => new
                    {
                        n.Offset, Instrument = n.Instrument.ToString(), Zone = n.Zone.ToString(), Dynamic = n.Dynamic.ToString(), Articulation = n.Articulation.ToString(),
                    }),
                };
            }),
            Suggestions = review.Suggestions.Count,
        });
    }

    private static JsonElement SuggestImport(MainWindowViewModel vm, BridgeRequest request)
    {
        var review = OpenReview(vm);
        if (Param(request, "suggestions") is not { ValueKind: JsonValueKind.Array } items)
            throw new ArgumentException("'suggestions' is required.");
        var suggestions = items.EnumerateArray().Select((s, i) =>
        {
            string? Field(string name) => s.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            T? EnumOf<T>(string name) where T : struct, Enum => Field(name) is { Length: > 0 } text
                ? Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value
                    : throw new ArgumentException($"Suggestion {i + 1}: '{text}' is not a {typeof(T).Name}.")
                : null;
            return new NoteSuggestion(
                s.TryGetProperty("bar", out var bar) ? bar.GetInt32() : throw new ArgumentException($"Suggestion {i + 1}: 'bar' is required."),
                s.TryGetProperty("offset", out var offset) ? offset.GetInt32() : throw new ArgumentException($"Suggestion {i + 1}: 'offset' is required."),
                EnumOf<DrumInstrument>("instrument") ?? throw new ArgumentException($"Suggestion {i + 1}: 'instrument' is required."),
                EnumOf<DrumInstrument>("to"), EnumOf<Articulation>("articulation"),
                s.TryGetProperty("remove", out var remove) && remove.ValueKind == JsonValueKind.True,
                Field("reason") ?? "", s.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number ? Math.Clamp(c.GetDouble(), 0, 1) : 0);
        }).ToList();
        var (added, refused) = review.AddSuggestions(suggestions);
        return Ok(new { Added = added, Refused = refused, Total = review.Suggestions.Count, Note = "The player accepts or rejects each one in the import review." });
    }

    /// <summary>The song of a new exercise; refused with the reason when the grid or the song is not valid.</summary>
    public static Song Exercise(string title, string? description, IReadOnlyList<string> tags, double bpm, string grid)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("'title' is required.");
        var song = new Song
        {
            Metadata = new SongMetadata(title) { Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(), Tags = tags },
            InitialTempoBpm = bpm,
            Measures = DrumGrid.ParseBars(grid),
        };
        if (song.Validate().FirstOrDefault() is { } problem)
            throw new ArgumentException($"The exercise is not valid: {problem}.");
        return song;
    }

    private static JsonElement? Param(BridgeRequest request, string name) =>
        request.Params is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static string? Text(BridgeRequest request, string name) => Param(request, name)?.GetString();
    private static int? Number(BridgeRequest request, string name) => Param(request, name)?.GetInt32();
    private static double? Real(BridgeRequest request, string name) => Param(request, name)?.GetDouble();

    private static IReadOnlyList<string> Strings(BridgeRequest request, string name) => Param(request, name) is { ValueKind: JsonValueKind.Array } array
        ? [.. array.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Trim().Length > 0)]
        : [];
}
