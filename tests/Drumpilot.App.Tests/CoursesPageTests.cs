using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#54: courses (mockup 06): the path, unlocking with an A in Perform or by hand, playing an exercise.</summary>
public sealed class CoursesPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly StubDialogs _dialogs = new();
    private readonly LibraryService _library;
    private readonly CoursesPageViewModel _page;
    private readonly List<(string Title, int? Bpm, bool Perform)> _played = [];

    public CoursesPageTests()
    {
        _library = TestLibrary.Create(_dir);
        _page = new CoursesPageViewModel(new CommandRegistry(), _library, _dialogs, (song, entry, bpm, perform) => _played.Add((entry.Title, bpm, perform)));
        _page.RefreshAsync().GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        TempDirectory.Delete(_dir);
    }

    private Task<int> Exercise(string title) =>
        _library.AddAsync(new Song { Metadata = new SongMetadata(title), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique);

    private async Task<int> CourseWith(params int[] items)
    {
        await _page.NewCourseCommand.ExecuteAsync(null);
        var id = _page.SelectedCourse!.Id;
        foreach (var item in items)
        {
            _page.SelectedAddChoice = _page.AddChoices.Single(c => c.ItemId == item);
            await _page.AddCommand.ExecuteAsync(null);
            await Eventually.True(() => _page.Steps.Any(s => s.Entry.Id == item));
        }
        return id;
    }

    [Fact]
    public async Task The_page_starts_on_the_bookshelf_with_each_books_progress_and_a_book_opens_its_courses() // #201
    {
        _page.IsShelf.ShouldBeTrue();
        _page.Groups.ShouldHaveSingleItem().ProgressText.ShouldBe("Start one with New course"); // my courses, while empty
        var (a, b, c) = (await Exercise("Single strokes"), await Exercise("Double strokes"), await Exercise("Paradiddle"));
        var first = await CourseWith(a, b);
        _page.OpenBook!.Name.ShouldBe("My courses"); // a new course opens my courses
        var second = await CourseWith(c);
        await _library.RecordPerformAsync(a, PerformGrade.A, 85);
        await Eventually.True(() => _page.Groups.Single().Done == 1);

        _page.ShowShelfCommand.Execute(null);
        _page.IsShelf.ShouldBeTrue();
        _page.SelectedCourse.ShouldBeNull(); // nothing to practise from the shelf
        var mine = _page.Groups.Single();
        (mine.Done, mine.Total, mine.ProgressText, mine.Info).ShouldBe((1, 3, "1 of 3 exercises done", "2 courses"));
        mine.Share.ShouldBe(1 / 3.0);

        _page.OpenBookOfCommand.Execute(mine);
        _page.IsBookOpen.ShouldBeTrue();
        _page.Courses.Select(r => r.Id).ShouldBe([first, second]);
        _page.SelectedCourse!.Id.ShouldBe(second); // the course last shown in this book
        _page.SelectedCourse = _page.Courses[0];
        _page.ShowShelfCommand.Execute(null);
        _page.OpenBookOfCommand.Execute(_page.Groups.Single());
        _page.SelectedCourse!.Id.ShouldBe(first);
        _page.RemoveOpenBookCommand.CanExecute(null).ShouldBeFalse(); // my courses are no book to remove
    }

    [Fact]
    public async Task A_new_course_collects_exercises_from_the_library()
    {
        _page.HasCourses.ShouldBeFalse();
        var (a, b) = (await Exercise("Single strokes"), await Exercise("Double strokes"));
        await CourseWith(a, b);
        _page.SelectedCourse!.Name.ShouldBe("New course");
        _page.AddChoices.ShouldBeEmpty(); // both are in the course
        _page.Steps.Select(s => (s.Title, s.State)).ShouldBe([("Single strokes", StepState.Current), ("Double strokes", StepState.Locked)]);
        _page.SelectedCourse.ProgressText.ShouldBe("0 / 2 done");

        _page.NameText = "Hand Technique 1";
        await Eventually.True(() => _page.Courses.Single().Name == "Hand Technique 1");

        _page.SelectedStep = _page.Steps[1];
        await _page.MoveUpCommand.ExecuteAsync(null);
        await Eventually.True(() => _page.Steps[0].Title == "Double strokes");
        _page.SelectedStep!.Title.ShouldBe("Double strokes"); // the moved exercise stays selected
    }

    [Fact]
    public async Task An_A_in_Perform_passes_an_exercise_and_unlocks_the_next()
    {
        var (a, b) = (await Exercise("Single strokes"), await Exercise("Double strokes"));
        await CourseWith(a, b);
        _page.SelectedStep = _page.Steps[1];
        _page.IsLocked.ShouldBeTrue();
        _page.LockedText.ShouldBe("Locked: pass “Single strokes” first, or unlock it anyway.");
        await Eventually.True(() => _page.SelectedSong is not null);
        _page.PractiseCommand.CanExecute(null).ShouldBeFalse();

        // The steps are refilled when the library changes (#182): wait for the refilled ones, then read them.
        await _library.RecordPerformAsync(a, PerformGrade.B, 75);
        await Eventually.True(() => _page.Steps is [{ Entry.BestGrade: PerformGrade.B }, _]);
        _page.Steps[1].IsLocked.ShouldBeTrue(); // a B is not enough

        await _library.RecordPerformAsync(a, PerformGrade.A, 85);
        await Eventually.True(() => _page.Steps is [{ IsDone: true }, { State: StepState.Current }], "an A did not pass the exercise");
        _page.Courses.Single().ProgressText.ShouldBe("1 / 2 done");
    }

    [Fact]
    public async Task Unlock_anyway_opens_a_locked_exercise()
    {
        var (a, b) = (await Exercise("Single strokes"), await Exercise("Double strokes"));
        await CourseWith(a, b);
        _page.SelectedStep = _page.Steps[1];
        await _page.UnlockCommand.ExecuteAsync(null);
        await Eventually.True(() => _page.Steps[1].State == StepState.Open);
        _page.SelectedStep!.Title.ShouldBe("Double strokes");
        _page.IsLocked.ShouldBeFalse();
    }

    [Fact]
    public async Task Practise_continues_at_the_best_clean_tempo_and_Perform_plays_at_the_goal()
    {
        var a = await Exercise("Single strokes");
        await CourseWith(a);
        await Eventually.True(() => _page.SelectedSong is not null);
        _page.ContinueText.ShouldBe("Start practising");
        _page.PractiseCommand.Execute(null);

        await _library.RecordCleanTempoAsync(a, 96);
        await Eventually.True(() => _page.ContinueBpm == 101 && _page.SelectedSong is not null); // one step above the best (#56)
        _page.ContinueText.ShouldBe("Continue at 101 BPM");
        _page.BestCleanText.ShouldBe("Best clean 96 BPM");
        _page.PractiseCommand.Execute(null);
        _page.PerformCommand.Execute(null);
        _played.ShouldBe([("Single strokes", 60, false), ("Single strokes", 101, false), ("Single strokes", null, true)]); // practice starts at 60 (#56)
    }

    [Fact]
    public async Task Deleting_a_course_asks_and_keeps_its_exercises()
    {
        var a = await Exercise("Single strokes");
        await CourseWith(a);
        _dialogs.Answer = DialogChoice.Primary;
        await _page.DeleteCourseCommand.ExecuteAsync(null);
        await Eventually.True(() => !_page.HasCourses);
        _dialogs.Asked.Count.ShouldBe(1);
        (await _library.ListAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Clearing_an_exercises_history_asks_and_starts_its_progress_again() // #210
    {
        var (a, b) = (await Exercise("Single strokes"), await Exercise("Double strokes"));
        await CourseWith(a, b);
        _page.SelectedStep = _page.Steps[0];
        _page.ClearHistoryCommand.CanExecute(null).ShouldBeFalse(); // nothing to clear yet
        await _library.RecordCleanTempoAsync(a, 96);
        await _library.RecordPerformAsync(a, PerformGrade.A, 85);
        await Eventually.True(() => _page.Steps is [{ IsDone: true }, { State: StepState.Current }] && _page.SelectedStep?.Entry.BestGrade is not null);
        _page.ClearHistoryCommand.CanExecute(null).ShouldBeTrue();

        await _page.ClearHistoryCommand.ExecuteAsync(null); // cancelled
        _dialogs.Asked.Single().Message.ShouldContain("“Single strokes”");
        _page.Steps[0].IsDone.ShouldBeTrue();

        _dialogs.Answer = DialogChoice.Primary;
        await _page.ClearHistoryCommand.ExecuteAsync(null);
        await Eventually.True(() => _page.Steps is [{ IsDone: false }, { IsLocked: true }], "the course progress did not start again");
        (await _library.FindAsync(a))!.BestCleanBpm.ShouldBeNull();
        await Eventually.True(() => !_page.ClearHistoryCommand.CanExecute(null));
    }
}
