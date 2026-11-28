using System.IO.Compression;
using Drumpilot.Core.Content;
using Drumpilot.Core.Music;

namespace Drumpilot.Data.Tests;

/// <summary>#143: the .dtbook file (docs/book-format.md).</summary>
public sealed class BookFileTests
{
    private static MemoryStream Written(CourseBook book)
    {
        var stream = new MemoryStream();
        BookFile.Write(book, stream);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void The_starter_book_survives_writing_and_reading()
    {
        var book = StarterLibrary.Book;
        var read = BookFile.Read(Written(book));
        (read.Key, read.Name, read.Version, read.Description, read.Author).ShouldBe((book.Key, book.Name, book.Version, book.Description, book.Author));
        read.Courses.Select(c => (c.Name, c.Description, c.Exercises.Count)).ShouldBe(book.Courses.Select(c => (c.Name, c.Description, c.Exercises.Count)));
        var exercise = read.Courses[1].Exercises[2];
        var original = book.Courses[1].Exercises[2];
        exercise.BpmGoal.ShouldBe(original.BpmGoal);
        SongSerializer.ToJson(exercise.Song).ShouldBe(SongSerializer.ToJson(original.Song));
    }

    private static MemoryStream Zip(params (string Name, string Text)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }
        stream.Position = 0;
        return stream;
    }

    private static readonly string Song = SongSerializer.ToJson(new Song { Metadata = new SongMetadata("Rock 1"), Measures = [SampleSongs.Groove()] });

    [Theory]
    [InlineData("""{"format":2,"id":"a","name":"A","courses":["c.json"]}""", "this version reads format 1")]
    [InlineData("""{"format":1,"name":"A","courses":["c.json"]}""", "\"id\" is missing")]
    [InlineData("""{"format":1,"id":"a","name":"A","courses":[]}""", "no courses")]
    [InlineData("""{"format":1,"id":"a","name":"A","courses":["missing.json"]}""", "no missing.json")]
    [InlineData("""{"format":1,"id":"a","name":"A","version":"two","courses":["c.json"]}""", "wrong type")]
    [InlineData("{ not json", "book.json is not valid JSON")]
    public void A_broken_book_is_refused_with_the_reason(string bookJson, string reason)
    {
        var stream = Zip(("book.json", bookJson), ("c.json", $$"""{"name":"Rock","exercises":[{"bpmGoal":90,"song":{{Song}}}]}"""));
        Should.Throw<InvalidDataException>(() => BookFile.Read(stream)).Message.ShouldContain(reason);
    }

    [Theory]
    [InlineData("""{"name":"Rock","exercises":[]}""", "c.json has no exercises")]
    [InlineData("""{"name":"Rock","exercises":[{"bpmGoal":900,"song":{}}]}""", "outside 20–400 BPM")]
    [InlineData("""{"name":"Rock","exercises":[{"song":{}}]}""", "has no goal tempo")]
    [InlineData("""{"name":"Rock","exercises":[{"bpmGoal":90,"song":{"schemaVersion":1}}]}""", "")]
    public void A_broken_course_is_refused(string courseJson, string reason)
    {
        var stream = Zip(("book.json", """{"format":1,"id":"a","name":"A","courses":["c.json"]}"""), ("c.json", courseJson));
        Should.Throw<InvalidDataException>(() => BookFile.Read(stream)).Message.ShouldContain(reason);
    }

    [Fact]
    public void The_example_book_in_the_test_data_reads()
    {
        // docs/book-format.md points to it; it must stay readable when the song format changes.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "testdata")))
            dir = dir.Parent;
        using var file = File.OpenRead(Path.Combine(dir!.FullName, "testdata", "public", "books", "example.dpbook"));
        var book = BookFile.Read(file);
        (book.Key, book.Name, book.Version).ShouldBe(("example.grooves", "Example Groove Book", 1));
        book.Courses.Select(c => c.Name).ShouldBe(["Grooves A", "Styles A"]);
        book.ExerciseCount.ShouldBe(StarterLibrary.Courses.Where(c => c.Name is "Groove Basics" or "Styles").Sum(c => c.Exercises.Count));
    }

    [Fact]
    public void A_file_that_is_no_zip_is_not_a_book() =>
        Should.Throw<InvalidDataException>(() => BookFile.Read(new MemoryStream("plain text"u8.ToArray()))).Message.ShouldContain("not a book");
}
