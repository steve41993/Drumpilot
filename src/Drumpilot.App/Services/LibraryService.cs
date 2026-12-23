using Drumpilot.Core.Content;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Services;

/// <summary>
/// The library for the views (#17): the repository on a background thread, so the UI never waits for SQLite. The database is
/// created or migrated in the background at start; every call waits for that first.
/// </summary>
public sealed class LibraryService
{
    private readonly LibraryRepository _repository;
    private readonly ImportChoiceRepository _choices;
    private readonly CourseRepository _courses;
    private readonly BookRepository _books;
    private readonly HistoryRepository _history;
    private readonly GoalRepository _goals;
    private readonly Task _ready;

    public LibraryService(string databasePath)
    {
        DatabasePath = databasePath;
        _repository = new LibraryRepository(databasePath);
        _choices = new ImportChoiceRepository(databasePath);
        _courses = new CourseRepository(databasePath);
        _books = new BookRepository(databasePath);
        _history = new HistoryRepository(databasePath);
        _goals = new GoalRepository(databasePath);
        _ready = Task.Run(() => DrumpilotDb.Migrate(databasePath));
    }

    /// <summary>The database file; other stores of the library (watch folders, #121) open it as well.</summary>
    public string DatabasePath { get; }

    /// <summary>Completes once the database is created or migrated (other stores of the same database wait for it).</summary>
    public Task Ready => _ready;

    /// <summary>Raised after an item was added, changed or deleted, on the thread that made the change (the UI thread in the app).</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Runs <paramref name="refresh"/> after every change. A refresh that cannot read the database (gone or locked, e.g. a test
    /// profile deleted at its end) leaves the view as it was instead of ending the app from an async event handler.
    /// </summary>
    public void WhenChanged(Func<Task> refresh) => Changed += async (_, _) =>
    {
        try
        {
            await refresh();
        }
        catch (Exception e) when (e is System.Data.Common.DbException or IOException)
        {
        }
    };

    public Task<IReadOnlyList<LibraryEntry>> ListAsync() => Run(() => _repository.List());
    public Task<LibraryEntry?> FindAsync(int id) => Run(() => _repository.Find(id));
    public Task<Song?> LoadAsync(int id) => Run(() => _repository.Load(id));

    public async Task<int> AddAsync(Song song, LibraryItemType type) => Notify(await Write(() => _repository.Add(song, type)));

    /// <summary>A part of a song as a technique of its own (#55), linked to the song.</summary>
    public async Task<int> AddExcerptAsync(Song excerpt, double? bpmGoal, ExcerptOrigin origin) =>
        Notify(await Write(() => _repository.Add(excerpt, LibraryItemType.Technique, bpmGoal, origin: origin)));

    /// <summary>Stores an imported song with its original file (#32).</summary>
    public async Task<int> AddImportedAsync(Song song, LibraryItemType type, ImportSource source) =>
        Notify(await Write(() => _repository.Add(song, type, source: source)));

    /// <summary>Update item (#121): the reviewed song and the changed file replace the item's; its id (and progress) stays.</summary>
    public async Task<bool> ReplaceImportAsync(int id, Song song, LibraryItemType type, ImportSource source) =>
        Notify(await Write(() => _repository.ReplaceImport(id, song, type, source)));

    /// <summary>The item already imported from a file with this hash, or null.</summary>
    public Task<int?> FindImportAsync(string hash) => Run(() => _repository.FindBySourceHash(hash));

    /// <summary>The data folder (next to the database): the backing tracks are kept in its <c>media/backing</c> (#63).</summary>
    public string DataDirectory => Path.GetDirectoryName(Path.GetFullPath(DatabasePath))!;

    /// <summary>The full path of a backing track stored with an item.</summary>
    public string MediaPath(string relative) => Path.Combine(DataDirectory, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Attaches an audio file as the item's backing track (#63): a copy goes into <c>media/backing</c>, named by its SHA-256 (the
    /// same recording is kept once); the copy the item had before is deleted when no other item uses it.
    /// </summary>
    public async Task<bool> AttachBackingAsync(int id, string path)
    {
        var relative = await Task.Run(() =>
        {
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
            var name = $"media/backing/{hash}{Path.GetExtension(path).ToLowerInvariant()}";
            var target = MediaPath(name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target))
            {
                // Under its name only once it is complete (#235): half a copy would be taken for the recording from then on.
                var part = target + ".part";
                File.Copy(path, part, overwrite: true);
                File.Move(part, target, overwrite: true);
            }
            return name;
        });
        var before = (await FindAsync(id))?.Backing?.File;
        if (!Notify(await Write(() => SetBacking(id, relative, Path.GetFileName(path)))))
            return false;
        if (before != relative)
            await StartAfterIntroAsync(id);
        return true;
    }

    // #144: a recording of the whole song starts with the file's bar 1, so without its drumless intro the song starts after it.
    private async Task StartAfterIntroAsync(int id)
    {
        if (await FindAsync(id) is not { Backing: not null, Intro: null } || await SourceAsync(id) is not { } source || await LoadAsync(id) is not { } song)
            return;
        if (await Task.Run(() => ReadIntro(source, song)) is { } intro)
            Notify(await Write(() => _repository.SetBackingAlignment(id, SongIntro.Length(intro).Ms, [], 1)));
    }

    /// <summary>Removes the item's backing track (its copy goes when no other item uses it).</summary>
    public async Task<bool> RemoveBackingAsync(int id) => Notify(await Write(() => SetBacking(id, null, null)));

    /// <summary>Where the song starts in its backing track, in ms (#64).</summary>
    public async Task<bool> SetBackingOffsetAsync(int id, double offsetMs) => Notify(await Write(() => _repository.SetBackingOffset(id, offsetMs)));

    /// <summary>The alignment of the backing track (#64): its offset and the bars pinned to the recording.</summary>
    public async Task<bool> SetBackingAlignmentAsync(int id, double offsetMs, IReadOnlyList<Core.Music.BackingAnchor> anchors, double speed = 1) =>
        Notify(await Write(() => _repository.SetBackingAlignment(id, offsetMs, anchors, speed)));

    /// <summary>
    /// Plays the song's drumless intro before it, or not (#142), with or without a backing track (#180). Turning it on reads the bars
    /// the import left out again from the stored file. With a backing track the pinned bars and the start move with it, so the song
    /// stays where it was in the recording. Returns the number of intro bars (0: the song has none, null: no such item).
    /// </summary>
    public async Task<int?> SetIntroAsync(int id, bool play)
    {
        if (await FindAsync(id) is not { } entry)
            return null;
        var backing = entry.Backing;
        // Turned on, a recording that was never aligned (no pins, starting at 0:00) keeps its start: the intro begins with the recording.
        // Turned off, the song always starts after the intro (#144): its bar 1 was where the intro began.
        var aligned = backing is { } b && (b.Anchors.Count > 0 || b.OffsetMs != 0);
        if (!play)
        {
            if (entry.Intro is not { } old)
                return 0;
            var (bars, ms) = SongIntro.Length(old, backing?.Speed ?? 1);
            Notify(await Write(() => _repository.SetIntro(id, null, -bars, ms)));
            return 0;
        }
        if (entry.Intro is { } kept)
            return kept.Measures.Count;
        var source = await SourceAsync(id);
        var song = await LoadAsync(id);
        if (source is null || song is null)
            return 0;
        var intro = await Task.Run(() => ReadIntro(source, song));
        if (intro is null)
            return 0;
        var (played, length) = SongIntro.Length(intro, backing?.Speed ?? 1);
        // #146: without pins bar 1 never starts before the recording (an older start, e.g. the song at 0:00, gives 0:00).
        var shift = !aligned ? 0 : backing!.Anchors.Count == 0 ? -Math.Min(length, backing.OffsetMs) : -length;
        Notify(await Write(() => _repository.SetIntro(id, intro, played, shift)));
        return intro.Measures.Count;
    }

    // The bars of the file before the song (the import started at the first drum hit), empty.
    private static Song? ReadIntro(ImportSource source, Song song)
    {
        try
        {
            var file = Drumpilot.Notation.Import.FileImport.Read(source.Data, source.FileName);
            var track = file.DrumTrack ?? file.Tracks.FirstOrDefault(t => t.IsPercussion)?.Index ?? (file.Tracks.Count > 0 ? file.Tracks[0].Index : null);
            if (track is not { } index)
                return null;
            var full = file.ToSong(index).Song;
            var count = full.Measures.Count - song.Measures.Count;
            if (count <= 0)
                return null;
            var intro = ImportService.Trim(full, 0, count);
            return intro with { Metadata = new SongMetadata(""), Measures = [.. intro.Measures.Select(m => m with { Notes = [] })] };
        }
        catch (Drumpilot.Notation.Import.ImportException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes the drums from the item's backing track (#68, ADR-0008) with <paramref name="separator"/> and stores the drumless
    /// version next to the recording (it belongs to the recording: songs with the same one share it). Returns the stored file, or
    /// null without a backing track. Takes seconds to minutes.
    /// </summary>
    /// <exception cref="InvalidDataException">The recording cannot be decoded.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled.</exception>
    public async Task<string?> RemoveDrumsAsync(int id, Drumpilot.Audio.Stems.IDrumSeparator separator, IProgress<double>? progress = null,
        CancellationToken cancel = default)
    {
        if (await FindAsync(id) is not { Backing: { } backing })
            return null;
        var path = MediaPath(backing.File);
        return await Task.Run(() => OperatingSystem.IsWindows()
            ? Drumpilot.Audio.Stems.Drumless.Create(path, separator, progress, cancel)
            : throw new PlatformNotSupportedException("Decoding needs Windows (Media Foundation)."), cancel);
    }

    /// <summary>Deletes every drumless version of the item's recording (#169: also one the user brought); the drums play again.</summary>
    public async Task DeleteDrumlessAsync(int id)
    {
        if (await FindAsync(id) is { Backing: { } backing })
            Drumpilot.Audio.Stems.Drumless.DeleteAll(MediaPath(backing.File));
    }

    /// <summary>The best drumless version of a backing track (#68) and the model that made it, or null.</summary>
    public (string Path, string Model)? DrumlessOf(BackingInfo backing) => Drumpilot.Audio.Stems.Drumless.Best(MediaPath(backing.File));

    /// <summary>The mixer of a song (#66); not shown in the library, so the list is not refreshed.</summary>
    public Task<bool> SetMixAsync(int id, SongMix? mix) => Write(() => _repository.SetMix(id, mix));

    private bool SetBacking(int id, string? file, string? name)
    {
        var (found, previous) = _repository.SetBacking(id, file, name);
        if (previous != file)
            DropRecording(previous);
        return found;
    }

    // A recording no item uses any more goes, and its drumless versions with it (#68).
    private void DropRecording(string? file)
    {
        if (file is null || _repository.BackingInUse(file))
            return;
        try
        {
            File.Delete(MediaPath(file));
            Drumpilot.Audio.Stems.Drumless.DeleteAll(MediaPath(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    // #235: the item's recording goes with it, unless another item uses the same one.
    private bool Delete(int id)
    {
        var recording = _repository.Find(id)?.Backing?.File;
        if (!_repository.Delete(id))
            return false;
        DropRecording(recording);
        return true;
    }

    /// <summary>The file an item was imported from (#62); null for items written in the editor.</summary>
    public Task<ImportSource?> SourceAsync(int id) => Run(() => _repository.Source(id));
    public async Task<bool> UpdateAsync(int id, Song song) => Notify(await Write(() => _repository.Update(id, song)));
    public async Task<bool> SetTypeAsync(int id, LibraryItemType type) => Notify(await Write(() => _repository.SetType(id, type)));
    public async Task<bool> RenameAsync(int id, string title, string? artist) => Notify(await Write(() => _repository.Rename(id, title, artist)));
    public async Task<bool> SetBpmGoalAsync(int id, double? bpm) => Notify(await Write(() => _repository.SetBpmGoal(id, bpm)));
    public async Task<bool> RecordCleanTempoAsync(int id, double bpm) => await Write(() => _repository.RecordCleanTempo(id, bpm)) && Notify(true);
    public async Task<bool> SetPassRuleAsync(int id, Drumpilot.Core.Practice.PassRule? rule) => Notify(await Write(() => _repository.SetPassRule(id, rule)));
    public async Task<bool> SetStrictnessAsync(int id, Drumpilot.Core.Judging.Strictness? strictness) => Notify(await Write(() => _repository.SetStrictness(id, strictness)));
    public async Task<bool> RecordPerformAsync(int id, Drumpilot.Core.Judging.PerformGrade grade, double score) =>
        await Write(() => _repository.RecordPerform(id, grade, score)) && Notify(true);
    public async Task<bool> SetTagsAsync(int id, IEnumerable<string> tags) => Notify(await Write(() => _repository.SetTags(id, tags.ToList())));
    public async Task<bool> DeleteAsync(int id) => Notify(await Write(() => Delete(id)));

    /// <summary>Courses (#54); a change raises <see cref="Changed"/> like a change of the library.</summary>
    public Task<IReadOnlyList<CourseEntry>> CoursesAsync() => Run(_courses.List);
    public async Task<int> CreateCourseAsync(string name) => Notify(await Write(() => _courses.Create(name)));

    /// <summary>The books of courses (#143): the built-in one first.</summary>
    public Task<IReadOnlyList<BookEntry>> BooksAsync() => Run(_books.List);

    /// <summary>
    /// Adds a book of courses or updates it (#143, same key) in one change. Its exercises are bundled techniques of the book (Courses
    /// page only); one the book had before (same title) gets the new notes and goal and keeps its progress. A course of the book keeps
    /// its "unlock anyway" steps; courses the new version no longer has are removed. A starter course from before books joins the
    /// built-in book when all its exercises came with it.
    /// </summary>
    public async Task<BookInstall> InstallBookAsync(CourseBook book, bool builtIn = false) => Notify(await Write(() =>
    {
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var bookId = _books.Save(book.Key, book.Name, book.Version, book.Description, book.Author, builtIn);
        var items = _repository.List(LibraryItemType.Technique).Where(e => e.IsBundled && e.BookKey == book.Key).ToList();
        foreach (var old in _courses.List().Where(c => c.BookId is null && c.Steps.Count > 0 && book.Courses.Any(b => Same(b.Name, c.Name))
                                                       && c.Steps.All(s => items.Any(i => i.Id == s.ItemId))))
            _courses.SetBook(old.Id, bookId);
        var stored = _courses.List().Where(c => c.BookId == bookId).ToList();
        var (added, updated) = (0, 0);
        foreach (var course in book.Courses)
        {
            var path = new List<int>();
            foreach (var (song, goal) in course.Exercises)
            {
                if (items.FirstOrDefault(i => i.Title == song.Metadata.Title) is { } known)
                {
                    _repository.Update(known.Id, song);
                    _repository.SetBpmGoal(known.Id, goal);
                    path.Add(known.Id);
                }
                else
                {
                    var id = _repository.Add(song, LibraryItemType.Technique, goal, bundled: true, bookKey: book.Key);
                    items.Add(new LibraryEntry(id, LibraryItemType.Technique, song.Metadata.Title, null, [], goal, null, null, default, null) { IsBundled = true, BookKey = book.Key });
                    path.Add(id);
                }
            }
            if (stored.FirstOrDefault(c => Same(c.Name, course.Name)) is { } existing)
            {
                _courses.Rename(existing.Id, course.Name);
                _courses.SetDescription(existing.Id, course.Description);
                _courses.SetPath(existing.Id, [.. path.Distinct()]);
                updated++;
            }
            else
            {
                _courses.SetPath(_courses.Create(course.Name, course.Description, bookId), [.. path.Distinct()]);
                added++;
            }
        }
        var removed = 0;
        foreach (var stale in stored.Where(c => !book.Courses.Any(b => Same(b.Name, c.Name))))
            removed += _courses.Delete(stale.Id) ? 1 : 0;
        return new BookInstall(bookId, added, updated, removed);
    }));

    /// <summary>Removes an imported book with its courses (#143); its exercises and their progress stay for importing it again.</summary>
    public async Task<bool> RemoveBookAsync(int id) => Notify(await Write(() => _books.Delete(id)));

    public async Task<bool> SetCourseDescriptionAsync(int id, string description) => Notify(await Write(() => _courses.SetDescription(id, description)));

    public async Task<bool> RenameCourseAsync(int id, string name) => Notify(await Write(() => _courses.Rename(id, name)));
    public async Task<bool> DeleteCourseAsync(int id) => Notify(await Write(() => _courses.Delete(id)));
    public async Task<bool> AddToCourseAsync(int courseId, int itemId) => Notify(await Write(() => _courses.Add(courseId, itemId)));
    public async Task<bool> RemoveFromCourseAsync(int stepId) => Notify(await Write(() => _courses.Remove(stepId)));
    public async Task<bool> MoveInCourseAsync(int stepId, int delta) => Notify(await Write(() => _courses.Move(stepId, delta)));
    public async Task<bool> UnlockAsync(int stepId) => Notify(await Write(() => _courses.Unlock(stepId)));

    /// <summary>Stores a run with its hits on the practice day it ended (local time, #57); the library shows it as practised.</summary>
    public async Task<int> RecordRunAsync(RunRecord run) =>
        Notify(await Write(() => _history.Record(run, DateOnly.FromDateTime(run.EndedAt.LocalDateTime))));

    /// <summary>Clears an item's practice history (#210, <see cref="HistoryRepository.ClearItem"/>); returns how many runs went.</summary>
    public async Task<int> ClearHistoryAsync(int id) => Notify(await Write(() => _history.ClearItem(id)));

    /// <summary>The stored runs of an item, or all, oldest first (#57).</summary>
    public Task<IReadOnlyList<PracticeRun>> RunsAsync(int? itemId = null) => Run(() => _history.Runs(itemId));

    public Task<IReadOnlyList<RunHit>> HitsAsync(int runId) => Run(() => _history.Hits(runId));
    public Task<IReadOnlyList<PracticeSession>> SessionsAsync() => Run(_history.Sessions);

    /// <summary>Practice goals (#61); a change raises <see cref="Changed"/>.</summary>
    public Task<IReadOnlyList<PracticeGoal>> GoalsAsync() => Run(_goals.List);
    public async Task<int> AddGoalAsync(GoalKind kind, double target, int? itemId = null, Core.Music.InstrumentGroup? group = null) =>
        Notify(await Write(() => _goals.Add(kind, target, itemId, group)));
    public async Task<bool> RemoveGoalAsync(int id) => Notify(await Write(() => _goals.Remove(id)));

    /// <summary>The mean offset of an instrument group's hits since a moment (#61); null without hits.</summary>
    public Task<(double MeanMs, int Hits)?> GroupOffsetAsync(Core.Music.InstrumentGroup group, DateTimeOffset since) =>
        Run(() => _history.GroupOffset(group, since));

    /// <summary>The best clean tempo each time it rose, of an item or all (#60).</summary>
    public Task<IReadOnlyList<CleanTempo>> CleanTemposAsync(int? itemId = null) => Run(() => _history.CleanTempos(itemId));

    /// <summary>The import review's remembered sound choices (#122).</summary>
    public Task<IReadOnlyList<RememberedSound>> ImportChoicesAsync() => Run(_choices.List);
    public Task<bool> RememberImportChoicesAsync(IReadOnlyList<RememberedSound> choices) => Write(() => { _choices.Remember(choices); return true; });
    public Task<int> ForgetImportChoicesAsync() => Write(_choices.Forget);

    /// <summary>Operations in flight, including the refreshes they trigger (the dev bridge waits for them).</summary>
    public bool IsBusy => Volatile.Read(ref _busy) > 0;

    private int _busy;
    private readonly Lock _writeLock = new();
    private Task _lastWrite = Task.CompletedTask;

    // Changes run one after the other, in the order they were made: two quick edits of an item (title, then artist) must not
    // overtake each other on the thread pool. A failed change does not stop the ones after it.
    private Task<T> Write<T>(Func<T> work)
    {
        lock (_writeLock)
        {
            var write = After(_lastWrite, work);
            _lastWrite = write;
            return write;
        }
    }

    private async Task<T> After<T>(Task previous, Func<T> work)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await Run(work);
    }
    // The work runs on the thread pool; the awaits come back to the caller's (UI) thread, so results and Changed arrive there.
    private async Task<T> Run<T>(Func<T> work)
    {
        Interlocked.Increment(ref _busy);
        try
        {
            await _ready;
            return await Task.Run(work);
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
        }
    }

    private T Notify<T>(T result)
    {
        // Count the change until its listeners have started their refresh (they call Run themselves).
        Interlocked.Increment(ref _busy);
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            Interlocked.Decrement(ref _busy);
        }
        return result;
    }
}

/// <summary>What installing a book did (#143): its id and the courses added, updated and removed.</summary>
public sealed record BookInstall(int BookId, int Added, int Updated, int Removed);
