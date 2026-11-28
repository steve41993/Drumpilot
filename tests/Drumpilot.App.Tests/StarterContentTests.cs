using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Content;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#56, #143: the starter library is the built-in book; more books are imported, updated and removed.</summary>
public sealed class StarterContentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;
    private readonly StubDialogs _dialogs = new() { Answer = DialogChoice.Primary };

    public StarterContentTests() => _library = TestLibrary.Create(_dir);

    public void Dispose() => TempDirectory.Delete(_dir);

    private static int ExerciseCount => StarterLibrary.Courses.Sum(c => c.Exercises.Count);

    private CoursesPageViewModel Page() => new(new CommandRegistry(), _library, _dialogs, (_, _, _, _) => { });

    private static StarterExercise Exercise(string title, double goal = 90) =>
        new(new Song { Metadata = new SongMetadata(title) { Description = $"About {title}" }, Measures = [SampleSongs.Groove()] }, goal);

    private static CourseBook Grooves(int version, params StarterCourse[] courses) =>
        new("example.grooves", "Groove Book", version, courses) { Description = "Grooves to learn", Author = "A. Drummer" };

    private string Save(CourseBook book)
    {
        Directory.CreateDirectory(_dir); // the library makes it in the background
        var path = Path.Combine(_dir, $"{book.Key}-{book.Version}{BookFile.Extension}");
        using var file = File.Create(path);
        BookFile.Write(book, file);
        return path;
    }

    [Fact]
    public async Task A_new_profile_gets_the_built_in_book_once_with_its_exercises_and_goals()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        await StarterContent.InstallOnceAsync(_library, store);
        var book = (await _library.BooksAsync()).ShouldHaveSingleItem();
        (book.Key, book.IsBuiltIn, book.Version).ShouldBe((StarterLibrary.BookKey, true, StarterLibrary.Version));
        var courses = await _library.CoursesAsync();
        courses.Select(c => c.Name).ShouldBe(StarterLibrary.Courses.Select(c => c.Name));
        courses.ShouldAllBe(c => c.BookId == book.Id);
        courses.Sum(c => c.Steps.Count).ShouldBe(ExerciseCount);
        var items = await _library.ListAsync();
        items.Count.ShouldBe(ExerciseCount);
        items.ShouldAllBe(i => i.Type == LibraryItemType.Technique && i.BpmGoal > 0 && i.Tags.Contains(StarterLibrary.Tag) && i.IsBundled
                               && i.BookKey == StarterLibrary.BookKey);
        items.Single(i => i.Title == "Single paradiddle").BpmGoal.ShouldBe(110);
        store.Load().StarterLibraryVersion.ShouldBe(StarterLibrary.Version);

        await StarterContent.InstallOnceAsync(_library, store); // already installed: nothing again
        (await _library.CoursesAsync()).Count.ShouldBe(courses.Count);
        (await _library.ListAsync()).Count.ShouldBe(ExerciseCount);
    }

    [Fact]
    public async Task Bundled_exercises_live_on_the_courses_page_only_and_a_book_s_courses_are_read_only()
    {
        // Owner: the starter courses' exercises do not appear in the library. #143: a book comes as it is.
        var own = await _library.AddAsync(new Song { Metadata = new SongMetadata("My warm-up"), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique);
        await _library.InstallBookAsync(StarterLibrary.Book, builtIn: true);
        var library = new LibraryPageViewModel(new CommandRegistry(), _library, new StubDialogs(), _ => Task.FromResult(true));
        await library.RefreshAsync();
        library.Items.ShouldHaveSingleItem().Id.ShouldBe(own);

        var courses = Page();
        await courses.RefreshAsync();
        courses.IsShelf.ShouldBeTrue(); // #201: the page starts on the bookshelf
        courses.OpenBookOfCommand.Execute(courses.Groups[0]);
        courses.Steps.Count.ShouldBe(StarterLibrary.Courses[0].Exercises.Count);
        courses.SelectedStep = courses.Steps[0];
        courses.CanShowInLibrary.ShouldBeFalse();
        courses.ShowInLibraryItemCommand.CanExecute(null).ShouldBeFalse();
        courses.IsBookCourse.ShouldBeTrue();
        courses.BookText.ShouldContain(StarterLibrary.Book.Name);
        courses.DeleteCourseCommand.CanExecute(null).ShouldBeFalse();
        courses.RemoveCommand.CanExecute(null).ShouldBeFalse();
        courses.MoveDownCommand.CanExecute(null).ShouldBeFalse();
        courses.SelectedAddChoice = courses.AddChoices.Single(); // "My warm-up", the library's own items only
        courses.AddCommand.CanExecute(null).ShouldBeFalse();
        courses.DescriptionText = "My notes"; // not saved for a book's course
        courses.UnlockCommand.CanExecute(null).ShouldBeFalse(); // the first exercise is open anyway
        await courses.RefreshAsync();
        courses.DescriptionText.ShouldBe(StarterLibrary.Courses[0].Description);
    }

    [Fact]
    public async Task Starter_courses_from_before_books_join_the_built_in_book_and_keep_the_progress()
    {
        // A profile of version 3: the starter courses without a book, with progress; the gallop had one kick before version 2.
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var styles = StarterLibrary.Courses.Single(c => c.Name == "Styles");
        var gallop = styles.Exercises.Single(e => e.Song.Metadata.Title == "Double bass gallop");
        var old = gallop.Song with
        {
            Metadata = gallop.Song.Metadata with { Description = null },
            Measures = [DrumGrid.Bar(16, null, (DrumInstrument.Kick, "x-xx x-xx x-xx x-xx"))],
        };
        await _library.CoursesAsync(); // the database is migrated
        var id = new LibraryRepository(_library.DatabasePath).Add(old, LibraryItemType.Technique, 100, bundled: true, bookKey: StarterLibrary.BookKey);
        var courseRepository = new CourseRepository(_library.DatabasePath);
        var course = courseRepository.Create("Styles");
        courseRepository.Add(course, id);
        var mine = courseRepository.Create("My routine");
        await _library.RecordCleanTempoAsync(id, 96);
        store.Save(store.Load() with { StarterLibraryVersion = 3 });

        await StarterContent.InstallOnceAsync(_library, store);
        var song = (await _library.LoadAsync(id))!;
        song.Metadata.Description.ShouldBe(gallop.Song.Metadata.Description);
        song.Measures[0].Notes.ShouldContain(n => n.Instrument == DrumInstrument.Kick2);
        var entry = (await _library.FindAsync(id))!;
        (entry.BpmGoal, entry.BestCleanBpm).ShouldBe((120, 96)); // the new goal, the progress kept
        var all = await _library.CoursesAsync();
        var book = (await _library.BooksAsync()).Single();
        all.Single(c => c.Id == course).ShouldSatisfyAllConditions(
            c => c.BookId.ShouldBe(book.Id), // the same course, now in the book
            c => c.Description.ShouldBe(styles.Description),
            c => c.Steps.Count.ShouldBe(styles.Exercises.Count));
        all.Single(c => c.Id == mine).BookId.ShouldBeNull(); // the user's own course stays theirs
        all.Count(c => c.BookId == book.Id).ShouldBe(StarterLibrary.Courses.Count);
        store.Load().StarterLibraryVersion.ShouldBe(StarterLibrary.Version);

        var page = Page();
        await page.RefreshAsync();
        page.Groups.Select(g => g.Name).ShouldBe([StarterLibrary.Book.Name, "My courses"]);
        page.Groups[1].Courses.ShouldHaveSingleItem().Name.ShouldBe("My routine");
        page.Groups[0].CanRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task A_book_file_is_imported_after_asking_and_updated_by_a_newer_version_keeping_the_progress()
    {
        var v1 = Grooves(1, new StarterCourse("Rock", "Rock grooves", [Exercise("Rock 1"), Exercise("Rock 2")]),
            new StarterCourse("Funk", "Funk grooves", [Exercise("Funk 1")]));
        var page = Page();
        (await page.ImportBookAsync(Save(v1))).ShouldBeTrue();
        _dialogs.Asked.Single().Message.ShouldBe("Add the book “Groove Book” (version 1) by A. Drummer? It has 2 courses with 3 exercises.");
        page.Groups.Select(g => g.Name).ShouldBe(["Groove Book", "My courses"]); // #201: my courses stay on the shelf while empty
        page.OpenBook!.Name.ShouldBe("Groove Book"); // the imported book opens
        page.Groups[0].Info.ShouldBe("Version 1 · 2 courses");
        page.Groups[0].Tip.ShouldContain("A. Drummer");
        page.SelectedCourse!.Name.ShouldBe("Rock");
        page.IsBookCourse.ShouldBeTrue();

        // Progress on Rock 2, and Funk 1 unlocked by hand.
        var items = await _library.ListAsync();
        var rock2 = items.Single(i => i.Title == "Rock 2").Id;
        await _library.RecordCleanTempoAsync(rock2, 80);
        var rock = (await _library.CoursesAsync()).Single(c => c.Name == "Rock");
        await _library.UnlockAsync(rock.Steps[1].Id);

        // Version 2: Rock 2 has a new goal, Rock 3 is new, Funk is gone, Shuffle is new.
        var v2 = Grooves(2, new StarterCourse("Rock", "Rock grooves, revised", [Exercise("Rock 1"), Exercise("Rock 2", 100), Exercise("Rock 3")]),
            new StarterCourse("Shuffle", "", [Exercise("Shuffle 1")]));
        _dialogs.Asked.Clear();
        (await page.ImportBookAsync(Save(v2))).ShouldBeTrue();
        _dialogs.Asked.Single().Message.ShouldBe("Update “Groove Book” from version 1 to 2? It has 2 courses now. Your progress stays.");
        var courses = (await _library.CoursesAsync()).Where(c => c.BookId is not null).ToList();
        courses.Select(c => c.Name).ShouldBe(["Rock", "Shuffle"], ignoreOrder: true);
        var updated = courses.Single(c => c.Name == "Rock");
        updated.Id.ShouldBe(rock.Id);
        updated.Description.ShouldBe("Rock grooves, revised");
        updated.Steps.Select(s => s.ItemId).Take(2).ShouldBe(rock.Steps.Select(s => s.ItemId));
        updated.Steps[1].UnlockedManually.ShouldBeTrue();
        updated.Steps.Count.ShouldBe(3);
        var entry = (await _library.FindAsync(rock2))!;
        (entry.BpmGoal, entry.BestCleanBpm).ShouldBe((100, 80));
        (await _library.BooksAsync()).Single().Version.ShouldBe(2);

        // The same version again asks differently; cancelling changes nothing.
        _dialogs.Asked.Clear();
        _dialogs.Answer = DialogChoice.Cancel;
        (await page.ImportBookAsync(Save(v2))).ShouldBeFalse();
        _dialogs.Asked.Single().Message.ShouldStartWith("You have “Groove Book” in version 2; this file is version 2.");
    }

    [Fact]
    public async Task Removing_a_book_removes_its_courses_and_importing_it_again_brings_the_progress_back()
    {
        var book = Grooves(1, new StarterCourse("Rock", "", [Exercise("Rock 1")]));
        var page = Page();
        await page.ImportBookAsync(Save(book));
        var item = (await _library.ListAsync()).Single().Id;
        await _library.RecordCleanTempoAsync(item, 85);

        await page.RemoveBookCommand.ExecuteAsync(page.Groups.First());
        _dialogs.Asked.Last().Title.ShouldBe("Remove book");
        await Eventually.True(() => page.Groups.Count == 1 && page.IsShelf); // only my courses (empty) on the shelf; the open book closed
        (await _library.CoursesAsync()).ShouldBeEmpty();
        (await _library.BooksAsync()).ShouldBeEmpty();
        (await _library.FindAsync(item))!.BestCleanBpm.ShouldBe(85); // the exercise stays, hidden

        await page.ImportBookAsync(Save(book));
        (await _library.CoursesAsync()).Single().Steps.Single().ItemId.ShouldBe(item);
        (await _library.ListAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_built_in_book_is_never_removed_or_imported_over()
    {
        await _library.InstallBookAsync(StarterLibrary.Book, builtIn: true);
        var page = Page();
        await page.RefreshAsync();
        await page.RemoveBookCommand.ExecuteAsync(page.Groups[0]);
        (await _library.BooksAsync()).Count.ShouldBe(1);

        (await page.ImportBookAsync(Save(StarterLibrary.Book))).ShouldBeFalse();
        _dialogs.Asked.Single().Message.ShouldBe("This is the book that comes with Drumpilot. It is updated with the app.");
    }

    [Fact]
    public async Task A_file_that_is_not_a_book_is_refused_with_the_reason()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "broken.dtbook");
        await File.WriteAllTextAsync(path, "not a zip", TestContext.Current.CancellationToken);
        var page = Page();
        (await page.ImportBookAsync(path)).ShouldBeFalse();
        var asked = _dialogs.Asked.Single();
        asked.Message.ShouldBe("“broken.dtbook” could not be imported: The file is not a book (no zip archive).");
        asked.Cancel.ShouldBeEmpty(); // one answer only
        (await _library.BooksAsync()).ShouldBeEmpty();
    }
}
