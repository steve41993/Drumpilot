using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>A course (#54, table <c>Courses</c>): an ordered path of technique exercises from the library.</summary>
public sealed class Course
{
    public int Id { get; set; }

    /// <summary>Single user for now (ADR-0003).</summary>
    public int ProfileId { get; set; } = 1;

    public required string Name { get; set; }

    /// <summary>What the course is about and what to look out for (#56); empty for none.</summary>
    public string Description { get; set; } = "";

    /// <summary>The book the course belongs to (#143); null = the user's own ("My courses"). Removing the book removes the course.</summary>
    public int? BookId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A book of courses (#143, table <c>Books</c>): the built-in starter book or one imported from a .dpbook file.</summary>
public sealed class Book
{
    public int Id { get; set; }

    /// <summary>The book's own id from its file (e.g. "drumpilot.starter"): importing the same key again updates the book.</summary>
    public required string Key { get; set; }

    public required string Name { get; set; }
    public int Version { get; set; }
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";

    /// <summary>The starter book that comes with the app: read-only and never removed.</summary>
    public bool IsBuiltIn { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>A book as listed (#143).</summary>
public sealed record BookEntry(int Id, string Key, string Name, int Version, string Description, string Author, bool IsBuiltIn);

/// <summary>An exercise of a course at its place in the path (table <c>CourseItems</c>); deleting the course or the library item removes it.</summary>
public sealed class CourseItem
{
    public int Id { get; set; }
    public int CourseId { get; set; }
    public int LibraryItemId { get; set; }

    /// <summary>The place in the path, 0-based.</summary>
    public int Position { get; set; }

    /// <summary>"Unlock anyway" (mockup 06): open although the exercise before it is not done.</summary>
    public bool UnlockedManually { get; set; }
}

/// <summary>A course with its exercises in order (#54).</summary>
public sealed record CourseEntry(int Id, string Name, IReadOnlyList<CourseStep> Steps)
{
    /// <summary>What the course is about (#56); empty for none.</summary>
    public string Description { get; init; } = "";

    /// <summary>The course's book (#143); null = the user's own.</summary>
    public int? BookId { get; init; }
}

/// <summary>One exercise of a course: its library item and whether it was unlocked by hand.</summary>
public sealed record CourseStep(int Id, int ItemId, bool UnlockedManually);

/// <summary>Courses and their exercises (#54). Each call opens its own short-lived context.</summary>
public sealed class CourseRepository(string databasePath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Every course with its exercises in order, oldest course first.</summary>
    public IReadOnlyList<CourseEntry> List()
    {
        using var db = DrumpilotDb.Open(databasePath);
        var items = db.CourseItems.AsNoTracking().OrderBy(i => i.Position).ThenBy(i => i.Id).ToList();
        return db.Courses.AsNoTracking().OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).AsEnumerable()
            .Select(c => new CourseEntry(c.Id, c.Name, items.Where(i => i.CourseId == c.Id).Select(i => new CourseStep(i.Id, i.LibraryItemId, i.UnlockedManually)).ToList())
            {
                Description = c.Description,
                BookId = c.BookId,
            })
            .ToList();
    }

    public int Create(string name, string description = "", int? bookId = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var course = new Course { Name = Clean(name), Description = description.Trim(), BookId = bookId, CreatedAt = _clock.GetUtcNow() };
        db.Courses.Add(course);
        db.SaveChanges();
        return course.Id;
    }

    public bool Rename(int id, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Courses.Find(id) is not { } course)
            return false;
        course.Name = Clean(name);
        db.SaveChanges();
        return true;
    }

    public bool SetDescription(int id, string description)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Courses.Find(id) is not { } course)
            return false;
        course.Description = description.Trim();
        db.SaveChanges();
        return true;
    }

    /// <summary>Deletes the course; its exercises stay in the library.</summary>
    public bool Delete(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Courses.Find(id) is not { } course)
            return false;
        db.Courses.Remove(course);
        db.SaveChanges();
        return true;
    }

    /// <summary>Adds a library item at the end of the path; an item already in the course is not added twice.</summary>
    public bool Add(int courseId, int itemId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Courses.Find(courseId) is null || db.LibraryItems.Find(itemId) is null
            || db.CourseItems.Any(i => i.CourseId == courseId && i.LibraryItemId == itemId))
            return false;
        var position = db.CourseItems.Where(i => i.CourseId == courseId).Select(i => (int?)i.Position).Max() + 1 ?? 0;
        db.CourseItems.Add(new CourseItem { CourseId = courseId, LibraryItemId = itemId, Position = position });
        db.SaveChanges();
        return true;
    }

    public bool Remove(int stepId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.CourseItems.Find(stepId) is not { } step)
            return false;
        db.CourseItems.Remove(step);
        db.SaveChanges();
        Renumber(db, step.CourseId);
        return true;
    }

    /// <summary>Moves an exercise one place earlier (−1) or later (+1) in its path.</summary>
    public bool Move(int stepId, int delta)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.CourseItems.Find(stepId) is not { } step)
            return false;
        var path = db.CourseItems.Where(i => i.CourseId == step.CourseId).OrderBy(i => i.Position).ThenBy(i => i.Id).ToList();
        var from = path.IndexOf(step);
        var to = from + delta;
        if (to < 0 || to >= path.Count)
            return false;
        (path[from], path[to]) = (path[to], path[from]);
        for (var i = 0; i < path.Count; i++)
            path[i].Position = i;
        db.SaveChanges();
        return true;
    }

    /// <summary>
    /// Makes the path exactly these items in this order (#143, a book's course after an update). Steps that stay keep their "unlock
    /// anyway"; the others go.
    /// </summary>
    public bool SetPath(int courseId, IReadOnlyList<int> itemIds)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Courses.Find(courseId) is null)
            return false;
        var steps = db.CourseItems.Where(i => i.CourseId == courseId).ToList();
        db.CourseItems.RemoveRange(steps.Where(s => !itemIds.Contains(s.LibraryItemId)));
        for (var i = 0; i < itemIds.Count; i++)
        {
            if (steps.FirstOrDefault(s => s.LibraryItemId == itemIds[i]) is { } step)
                step.Position = i;
            else
                db.CourseItems.Add(new CourseItem { CourseId = courseId, LibraryItemId = itemIds[i], Position = i });
        }
        db.SaveChanges();
        return true;
    }

    /// <summary>Puts a course into a book (#143: a starter course from before books joins the built-in book).</summary>
    public bool SetBook(int courseId, int? bookId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Courses.Find(courseId) is not { } course)
            return false;
        course.BookId = bookId;
        db.SaveChanges();
        return true;
    }

    /// <summary>"Unlock anyway": the exercise is open although the one before it is not done.</summary>
    public bool Unlock(int stepId)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.CourseItems.Find(stepId) is not { } step)
            return false;
        step.UnlockedManually = true;
        db.SaveChanges();
        return true;
    }

    private static void Renumber(DrumpilotDb db, int courseId)
    {
        var path = db.CourseItems.Where(i => i.CourseId == courseId).OrderBy(i => i.Position).ThenBy(i => i.Id).ToList();
        for (var i = 0; i < path.Count; i++)
            path[i].Position = i;
        db.SaveChanges();
    }

    private static string Clean(string name) => string.IsNullOrWhiteSpace(name) ? "Course" : name.Trim();
}

/// <summary>Books of courses (#143). Each call opens its own short-lived context.</summary>
public sealed class BookRepository(string databasePath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The built-in book first, then the others by name.</summary>
    public IReadOnlyList<BookEntry> List()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.Books.AsNoTracking().AsEnumerable()
            .OrderByDescending(b => b.IsBuiltIn).ThenBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(b => new BookEntry(b.Id, b.Key, b.Name, b.Version, b.Description, b.Author, b.IsBuiltIn)).ToList();
    }

    public BookEntry? Find(string key) => List().FirstOrDefault(b => b.Key == key);

    /// <summary>Adds the book or updates its name, version and texts (same key); returns its id.</summary>
    public int Save(string key, string name, int version, string description, string author, bool builtIn)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var book = db.Books.FirstOrDefault(b => b.Key == key);
        if (book is null)
        {
            book = new Book { Key = key, Name = name, AddedAt = _clock.GetUtcNow() };
            db.Books.Add(book);
        }
        (book.Name, book.Version, book.Description, book.Author, book.IsBuiltIn) = (name, version, description, author, builtIn);
        db.SaveChanges();
        return book.Id;
    }

    /// <summary>Removes a book with its courses (#143); its exercises and their progress stay. The built-in book is never removed.</summary>
    public bool Delete(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.Books.Find(id) is not { IsBuiltIn: false } book)
            return false;
        db.Books.Remove(book);
        db.SaveChanges();
        return true;
    }
}
