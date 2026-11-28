using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Drumpilot.Core.Content;
using Drumpilot.Core.Music;

namespace Drumpilot.Data;

/// <summary>
/// The book file (#143, <c>.dpbook</c>; <c>.dtbook</c> from before #218 still imports; docs/book-format.md): a zip with <c>book.json</c> (id, name, version, description, author and
/// the course files in order) and one JSON file per course (name, description, exercises with their goal tempo and notes as song JSON).
/// </summary>
public static class BookFile
{
    public const string Extension = ".dpbook";

    /// <summary>The extension of book files from before the rename (#218); they still import.</summary>
    public const string OldExtension = ".dtbook";
    public const int Format = 1;

    /// <summary>The most a book may hold unpacked; a larger file is refused (a zip can unpack to far more than its size).</summary>
    private const long MaxUnpackedBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <exception cref="InvalidDataException">Not a book of a format this version knows, or one of its exercises is not a valid song.</exception>
    public static CourseBook Read(Stream stream)
    {
        try
        {
            return ReadZip(stream);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"A value of the book has the wrong type: {e.Message}"); // e.g. "version": "two"
        }
    }

    private static CourseBook ReadZip(Stream stream)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException("The file is not a book (no zip archive).");
        }
        using (zip)
        {
            if (zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes)
                throw new InvalidDataException("The book is too large.");
            var book = Json(zip, "book.json") as JsonObject ?? throw new InvalidDataException("book.json is not an object.");
            var format = book["format"]?.GetValue<int>() ?? 0;
            if (format is < 1 or > Format)
                throw new InvalidDataException($"The book has format {format}; this version reads format {Format}.");
            var key = Text(book, "id");
            var name = Text(book, "name");
            var version = book["version"]?.GetValue<int>() ?? 1;
            var courses = (book["courses"] as JsonArray ?? throw new InvalidDataException("book.json lists no courses."))
                .Select(c => Course(zip, c?.GetValue<string>() ?? throw new InvalidDataException("A course entry is empty."))).ToList();
            if (courses.Count == 0)
                throw new InvalidDataException("The book has no courses.");
            return new CourseBook(key, name, version, courses)
            {
                Description = book["description"]?.GetValue<string>() ?? "",
                Author = book["author"]?.GetValue<string>() ?? "",
            };
        }
    }

    /// <summary>Writes the book (tests now, exporting a course as a book later).</summary>
    public static void Write(CourseBook book, Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var files = book.Courses.Select((_, i) => $"courses/{i + 1:00}.json").ToList();
        WriteJson(zip, "book.json", new JsonObject
        {
            ["format"] = Format,
            ["id"] = book.Key,
            ["name"] = book.Name,
            ["version"] = book.Version,
            ["description"] = book.Description,
            ["author"] = book.Author,
            ["courses"] = new JsonArray([.. files.Select(f => (JsonNode)f)]),
        });
        for (var i = 0; i < book.Courses.Count; i++)
        {
            var course = book.Courses[i];
            WriteJson(zip, files[i], new JsonObject
            {
                ["name"] = course.Name,
                ["description"] = course.Description,
                ["exercises"] = new JsonArray([.. course.Exercises.Select(e => (JsonNode)new JsonObject
                {
                    ["bpmGoal"] = e.BpmGoal,
                    ["song"] = JsonNode.Parse(SongSerializer.ToJson(e.Song)),
                })]),
            });
        }
    }

    private static StarterCourse Course(ZipArchive zip, string file)
    {
        var course = Json(zip, file) as JsonObject ?? throw new InvalidDataException($"{file} is not an object.");
        var exercises = (course["exercises"] as JsonArray ?? throw new InvalidDataException($"{file} lists no exercises."))
            .Select((e, i) =>
            {
                var song = e?["song"] ?? throw new InvalidDataException($"Exercise {i + 1} of {file} has no song.");
                var goal = e["bpmGoal"]?.GetValue<double>() ?? throw new InvalidDataException($"Exercise {i + 1} of {file} has no goal tempo.");
                if (goal is < 20 or > 400)
                    throw new InvalidDataException($"Exercise {i + 1} of {file}: the goal tempo {goal} is outside 20–400 BPM.");
                return new StarterExercise(SongSerializer.FromJson(song.ToJsonString()), goal);
            }).ToList();
        if (exercises.Count == 0)
            throw new InvalidDataException($"{file} has no exercises.");
        return new StarterCourse(Text(course, "name"), course["description"]?.GetValue<string>() ?? "", exercises);
    }

    private static string Text(JsonObject json, string name) =>
        json[name]?.GetValue<string>() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : throw new InvalidDataException($"\"{name}\" is missing.");

    private static JsonNode? Json(ZipArchive zip, string file)
    {
        var entry = zip.GetEntry(file) ?? throw new InvalidDataException($"The book has no {file}.");
        using var reader = new StreamReader(entry.Open());
        try
        {
            return JsonNode.Parse(reader.ReadToEnd());
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{file} is not valid JSON: {e.Message}");
        }
    }

    private static void WriteJson(ZipArchive zip, string file, JsonNode json)
    {
        using var writer = new StreamWriter(zip.CreateEntry(file).Open());
        writer.Write(json.ToJsonString(Indented));
    }
}
