namespace Drumpilot.Core.Content;

/// <summary>
/// A book of courses (#143): a named, versioned set of courses with their exercises. The starter library is the built-in book; more
/// books are imported from <c>.dpbook</c> files (docs/book-format.md). <paramref name="Key"/> identifies the book: importing a book
/// with the same key again updates it.
/// </summary>
public sealed record CourseBook(string Key, string Name, int Version, IReadOnlyList<StarterCourse> Courses)
{
    /// <summary>What the book is about; empty for none.</summary>
    public string Description { get; init; } = "";

    /// <summary>Who wrote it; empty for unknown.</summary>
    public string Author { get; init; } = "";

    public int ExerciseCount => Courses.Sum(c => c.Exercises.Count);
}
