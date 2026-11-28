using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>What became of a file in a watch folder (#121).</summary>
public enum WatchState
{
    /// <summary>New, or changed since it was imported (<see cref="WatchedFile.LibraryItemId"/> set): waits for the review.</summary>
    ToReview,

    /// <summary>Its content is in the library.</summary>
    Imported,

    /// <summary>The player does not want it; listed again when the file changes.</summary>
    Dismissed,

    /// <summary>It could not be read (<see cref="WatchedFile.Error"/>).</summary>
    Error,
}

/// <summary>A file seen in a watch folder (table <c>WatchedFiles</c>, #121).</summary>
public sealed class WatchedFile
{
    public int Id { get; set; }
    public int ProfileId { get; set; } = 1;
    public required string Path { get; set; }
    public long Size { get; set; }

    /// <summary>Last write time (UTC ticks): with the size, it tells whether the file must be hashed again.</summary>
    public long LastWrite { get; set; }

    public required string Hash { get; set; }
    public WatchState State { get; set; }

    /// <summary>The library item imported from this path; with <see cref="WatchState.ToReview"/> the file changed since.</summary>
    public int? LibraryItemId { get; set; }

    public DateTimeOffset FirstSeen { get; set; }
    public string? Error { get; set; }
}

/// <summary>A watched file as the library shows it.</summary>
public sealed record WatchEntry(string Path, long Size, long LastWrite, string Hash, WatchState State, int? LibraryItemId, DateTimeOffset FirstSeen, string? Error)
{
    /// <summary>Imported before from this path, and the file changed since.</summary>
    public bool IsChanged => State == WatchState.ToReview && LibraryItemId is not null;
}

/// <summary>The watch folders' files (#121). Each call opens its own short-lived context.</summary>
public sealed class WatchRepository(string databasePath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public IReadOnlyList<WatchEntry> List()
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.WatchedFiles.AsNoTracking().OrderByDescending(f => f.FirstSeen).AsEnumerable().Select(ToEntry).ToList();
    }

    /// <summary>Adds or updates the file at <see cref="WatchEntry.Path"/>; a new file is first seen now.</summary>
    public void Save(WatchEntry entry)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var file = db.WatchedFiles.FirstOrDefault(f => f.Path == entry.Path);
        if (file is null)
            db.WatchedFiles.Add(file = new WatchedFile { Path = entry.Path, Hash = entry.Hash, FirstSeen = _clock.GetUtcNow() });
        else if (file.Hash != entry.Hash)
            file.FirstSeen = _clock.GetUtcNow(); // a changed file is news again
        (file.Size, file.LastWrite, file.Hash, file.State, file.LibraryItemId, file.Error) =
            (entry.Size, entry.LastWrite, entry.Hash, entry.State, entry.LibraryItemId, entry.Error);
        db.SaveChanges();
    }

    public int Remove(IReadOnlyCollection<string> paths)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.WatchedFiles.Where(f => paths.Contains(f.Path)).ExecuteDelete();
    }

    private static WatchEntry ToEntry(WatchedFile f) => new(f.Path, f.Size, f.LastWrite, f.Hash, f.State, f.LibraryItemId, f.FirstSeen, f.Error);
}
