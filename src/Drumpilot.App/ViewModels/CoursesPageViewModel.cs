using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Core.Content;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>A course in the list on the left of mockup 06: its name and how many exercises are done.</summary>
public sealed class CourseRow(CourseEntry course, int done)
{
    private static readonly CompositeFormat ProgressFormat = CompositeFormat.Parse(Strings.CoursesProgress);

    public CourseEntry Course { get; } = course;
    public int Id => Course.Id;

    /// <summary>The course's exercises that are done (the course rule: at least an A in Perform).</summary>
    public int Done { get; } = done;
    public string Name => Course.Name;
    public string ProgressText => string.Format(CultureInfo.CurrentCulture, ProgressFormat, Done, Course.Steps.Count);
    public double Share => Course.Steps.Count == 0 ? 0 : (double)Done / Course.Steps.Count;
}

/// <summary>
/// A book on the Courses page's bookshelf (#143, #201): its title, what it holds and how far the player is. The built-in book comes
/// first, imported books by name, and the user's own courses last ("My courses", <see cref="Book"/> null). Opening it shows its courses.
/// </summary>
public sealed class BookGroup(BookEntry? book, IReadOnlyList<CourseRow> courses)
{
    private static readonly CompositeFormat InfoFormat = CompositeFormat.Parse(Strings.BooksInfo);
    private static readonly CompositeFormat CoursesCountFormat = CompositeFormat.Parse(Strings.BooksCourses);
    private static readonly CompositeFormat ProgressFormat = CompositeFormat.Parse(Strings.BooksProgress);
    private static readonly CompositeFormat ByFormat = CompositeFormat.Parse(Strings.BooksBy);

    public BookEntry? Book { get; } = book;
    public IReadOnlyList<CourseRow> Courses { get; } = courses;
    public string Name => Book?.Name ?? Strings.BooksMine;

    /// <summary>Which book it is across refreshes: the book's key, "" for my courses.</summary>
    public string Key => Book?.Key ?? "";

    /// <summary>The exercises of its courses that are done, and all of them (#201).</summary>
    public int Done => Courses.Sum(c => c.Done);

    public int Total => Courses.Sum(c => c.Course.Steps.Count);

    public double Share => Total == 0 ? 0 : (double)Done / Total;

    /// <summary>"12 of 40 exercises done"; "Start one with New course" for empty "My courses".</summary>
    public string ProgressText => Courses.Count == 0 ? Strings.BooksNoCourses : string.Format(CultureInfo.CurrentCulture, ProgressFormat, Done, Total);

    /// <summary>"by A. Drummer" for a book with an author; "Your own courses" for my courses.</summary>
    public string Byline => Book is { } b ? b.Author.Length > 0 ? string.Format(CultureInfo.CurrentCulture, ByFormat, b.Author) : "" : Strings.BooksMineByline;

    /// <summary>"Version 3 · 4 courses" (a book) or "2 courses" (my courses).</summary>
    public string Info => Book is { } b ? string.Format(CultureInfo.CurrentCulture, InfoFormat, b.Version, CountText) : CountText;

    private string CountText => Courses.Count == 1 ? Strings.BooksCourse : string.Format(CultureInfo.CurrentCulture, CoursesCountFormat, Courses.Count);

    /// <summary>An imported book can be removed; the built-in one and my courses cannot.</summary>
    public bool CanRemove => Book is { IsBuiltIn: false };

    /// <summary>The book's description and author.</summary>
    public string Tip => Book is { } b
        ? string.Join(Environment.NewLine, new[] { b.Description, b.Author.Length > 0 ? $"{Strings.BooksAuthor}: {b.Author}" : "" }.Where(t => t.Length > 0))
        : Strings.BooksMineTip;
}

/// <summary>An exercise on the path of a course (mockup 06): done ✓, the current one (numbered) or locked 🔒.</summary>
public sealed class StepRow(CourseStep step, int number, LibraryEntry entry, StepState state)
{
    private static readonly CompositeFormat GoalFormat = CompositeFormat.Parse(Strings.LibraryGoal);
    private static readonly CompositeFormat BestFormat = CompositeFormat.Parse(Strings.LibraryBestCleanRow);

    public CourseStep Step { get; } = step;
    public LibraryEntry Entry { get; } = entry;
    public StepState State { get; } = state;
    public int Number { get; } = number;
    public string Title => Entry.Title;
    public bool IsDone => State == StepState.Done;
    public bool IsCurrent => State == StepState.Current;
    public bool IsLocked => State == StepState.Locked;
    public string Marker => State switch { StepState.Done => "✓", StepState.Locked => "🔒", _ => Number.ToString(CultureInfo.CurrentCulture) };

    /// <summary>"goal 90 · best 76 · B": what is left to do.</summary>
    public string Detail => string.Join(" · ", new[]
    {
        Entry.GoalTempo is { } goal ? string.Format(CultureInfo.CurrentCulture, GoalFormat, goal) : null,
        Entry.BestCleanBpm is { } best ? string.Format(CultureInfo.CurrentCulture, BestFormat, best) : null,
        Entry.BestGrade?.ToString(),
    }.Where(s => s is not null));
}

/// <summary>A library item that can be added to the selected course.</summary>
public sealed record CourseAddChoice(int ItemId, string Label);

/// <summary>
/// Courses (#54, mockup 06): ordered paths of exercises from the library. An exercise is done with at least an A in Perform (owner
/// decision from #40); the next one opens then, or earlier with "Unlock anyway". Every exercise stays in the library as well.
/// </summary>
public sealed partial class CoursesPageViewModel : PageViewModel
{
    private static readonly CompositeFormat ContinueFormat = CompositeFormat.Parse(Strings.CoursesContinue);
    private static readonly CompositeFormat GoalFormat = CompositeFormat.Parse(Strings.CoursesGoal);
    private static readonly CompositeFormat BestCleanFormat = CompositeFormat.Parse(Strings.CoursesBestClean);
    private static readonly CompositeFormat GradeFormat = CompositeFormat.Parse(Strings.CoursesGrade);
    private static readonly CompositeFormat LockedFormat = CompositeFormat.Parse(Strings.CoursesLockedHint);
    private static readonly CompositeFormat PassRuleFormat = CompositeFormat.Parse(Strings.LibraryPassRuleText);
    private static readonly CompositeFormat DeleteFormat = CompositeFormat.Parse(Strings.CoursesDeleteMessage);
    private static readonly CompositeFormat BookOfCourseFormat = CompositeFormat.Parse(Strings.BooksReadOnly);
    private static readonly CompositeFormat ImportAddFormat = CompositeFormat.Parse(Strings.BooksImportAdd);
    private static readonly CompositeFormat ImportUpdateFormat = CompositeFormat.Parse(Strings.BooksImportUpdate);
    private static readonly CompositeFormat ImportAgainFormat = CompositeFormat.Parse(Strings.BooksImportAgain);
    private static readonly CompositeFormat ImportFailedFormat = CompositeFormat.Parse(Strings.BooksImportFailed);
    private static readonly CompositeFormat RemoveBookFormat = CompositeFormat.Parse(Strings.BooksRemoveMessage);
    private static readonly CompositeFormat ByFormat = CompositeFormat.Parse(Strings.BooksBy);

    private readonly LibraryService _library;
    private readonly IDialogs _dialogs;
    private IReadOnlyList<CourseEntry> _courses = [];
    private IReadOnlyList<BookEntry> _books = [];
    private IReadOnlyList<LibraryEntry> _entries = [];
    private int _refreshVersion;
    private int _shownVersion;
    private int _detailVersion;
    private bool _filling;

    /// <param name="play">Opens an exercise in the play view: song, library entry, start tempo (null = the song's), Perform.</param>
    public CoursesPageViewModel(CommandRegistry commands, LibraryService library, IDialogs dialogs, Action<Song, LibraryEntry, int?, bool>? play = null)
        : base(Strings.NavCourses, CommandScope.Courses)
    {
        _library = library;
        _dialogs = dialogs;
        _play = play;
        _library.WhenChanged(RefreshAsync);
        PractiseTip = commands.Register("courses.practise", Strings.CommandCourseContinue, "P", CommandScope.Courses,
            () => PractiseCommand.Execute(null)).TitleWithGesture;
        PerformTip = commands.Register("courses.perform", Strings.CommandPerformItem, "Shift+P", CommandScope.Courses,
            () => PerformCommand.Execute(null)).TitleWithGesture;
        NewCourseTip = commands.Register("courses.new", Strings.CommandNewCourse, "Ctrl+N", CommandScope.Courses,
            () => NewCourseCommand.Execute(null)).TitleWithGesture;
        MoveUpTip = commands.Register("courses.moveUp", Strings.CommandCourseMoveUp, "Alt+Up", CommandScope.Courses,
            () => MoveUpCommand.Execute(null)).TitleWithGesture;
        MoveDownTip = commands.Register("courses.moveDown", Strings.CommandCourseMoveDown, "Alt+Down", CommandScope.Courses,
            () => MoveDownCommand.Execute(null)).TitleWithGesture;
        ShelfTip = commands.Register("courses.shelf", Strings.CommandBookshelf, "Alt+Left", CommandScope.Courses,
            () => ShowShelfCommand.Execute(null)).TitleWithGesture;
    }

    public string ShelfTip { get; }

    private readonly Action<Song, LibraryEntry, int?, bool>? _play;

    public string PractiseTip { get; }
    public string PerformTip { get; }
    public string NewCourseTip { get; }
    public string MoveUpTip { get; }
    public string MoveDownTip { get; }

    /// <summary>The open book's courses (#201), the list on the left.</summary>
    public ObservableCollection<CourseRow> Courses { get; } = [];

    /// <summary>The bookshelf (#143, #201): every book with courses, and my courses (also while empty).</summary>
    public ObservableCollection<BookGroup> Groups { get; } = [];

    /// <summary>The book whose courses are shown (#201); null = the bookshelf.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShelf), nameof(IsBookOpen))]
    [NotifyCanExecuteChangedFor(nameof(RemoveOpenBookCommand))]
    private BookGroup? _openBook;

    partial void OnOpenBookChanged(BookGroup? value)
    {
        if (!_filling)
            ShowBook(value, value is null ? null : _lastCourse.GetValueOrDefault(value.Key));
    }

    // The course last shown per book: opening the book again goes back to it.
    private readonly Dictionary<string, int> _lastCourse = [];

    public bool IsShelf => OpenBook is null;

    public bool IsBookOpen => OpenBook is not null;

    [RelayCommand]
    private void OpenBookOf(BookGroup? book) => OpenBook = book;

    [RelayCommand]
    private void ShowShelf() => OpenBook = null;

    [RelayCommand(CanExecute = nameof(CanRemoveOpenBook))]
    private Task RemoveOpenBook() => RemoveBook(OpenBook);

    private bool CanRemoveOpenBook() => OpenBook?.CanRemove ?? false;

    // The open book's courses in the list; the course shown stays when it is in it, else its first.
    private void ShowBook(BookGroup? book, int? course)
    {
        var wasFilling = _filling;
        _filling = true;
        try
        {
            Courses.Clear();
            foreach (var row in book?.Courses ?? [])
                Courses.Add(row);
            SelectedCourse = Courses.FirstOrDefault(c => c.Id == course) ?? Courses.FirstOrDefault();
            NameText = SelectedCourse?.Name ?? "";
            DescriptionText = SelectedCourse?.Course.Description ?? "";
        }
        finally
        {
            _filling = wasFilling;
        }
        OnPropertyChanged(nameof(HasCourses));
        OnPropertyChanged(nameof(IsBookCourse));
        OnPropertyChanged(nameof(CanEditCourse));
        OnPropertyChanged(nameof(BookText));
        FillSteps(keepStep: course is not null && SelectedCourse?.Id == course);
    }
    public ObservableCollection<StepRow> Steps { get; } = [];
    public ObservableCollection<CourseAddChoice> AddChoices { get; } = [];

    public bool HasCourses => Courses.Count > 0;
    public bool HasCourse => SelectedCourse is not null;
    public bool HasSteps => Steps.Count > 0;
    public bool HasStep => SelectedStep is not null;

    /// <summary>The exercise is in the library's list (a bundled starter exercise is not, #56).</summary>
    public bool CanShowInLibrary => SelectedStep is { Entry.IsBundled: false };

    /// <summary>A course of a book (#143) is read-only: its name, text and path come with the book.</summary>
    public bool IsBookCourse => SelectedCourse?.Course.BookId is not null;

    public bool CanEditCourse => SelectedCourse is not null && !IsBookCourse;

    /// <summary>"From the book “Drumpilot Starter Book” (version 4): …" for a course of a book.</summary>
    public string BookText => SelectedCourse?.Course.BookId is { } id && _books.FirstOrDefault(b => b.Id == id) is { } book
        ? string.Format(CultureInfo.CurrentCulture, BookOfCourseFormat, book.Name, book.Version) : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCourse), nameof(IsBookCourse), nameof(CanEditCourse), nameof(BookText))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCourseCommand), nameof(AddCommand), nameof(RemoveCommand), nameof(MoveUpCommand), nameof(MoveDownCommand))]
    private CourseRow? _selectedCourse;

    partial void OnSelectedCourseChanged(CourseRow? value)
    {
        if (value is not null && OpenBook is { } book)
            _lastCourse[book.Key] = value.Id;
        if (_filling)
            return;
        _filling = true;
        try
        {
            NameText = value?.Name ?? "";
            DescriptionText = value?.Course.Description ?? "";
        }
        finally
        {
            _filling = false;
        }
        FillSteps(keepStep: false);
    }

    /// <summary>What the selected course is about (#56); editing it saves it.</summary>
    [ObservableProperty]
    private string _descriptionText = "";

    partial void OnDescriptionTextChanged(string value)
    {
        if (!_filling && SelectedCourse is { } course && CanEditCourse && value.Trim() != course.Course.Description)
            _ = _library.SetCourseDescriptionAsync(course.Id, value);
    }

    /// <summary>The name of the selected course; typing renames it.</summary>
    [ObservableProperty]
    private string _nameText = "";

    partial void OnNameTextChanged(string value)
    {
        if (!_filling && SelectedCourse is { } course && CanEditCourse && !string.IsNullOrWhiteSpace(value) && value.Trim() != course.Name)
            _ = _library.RenameCourseAsync(course.Id, value);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStep), nameof(CanShowInLibrary), nameof(GoalText), nameof(BestCleanText), nameof(GradeText), nameof(PassRuleText),
        nameof(StrictnessText), nameof(LockedText), nameof(IsLocked), nameof(ContinueText), nameof(ContinueBpm), nameof(IsTechnique))]
    [NotifyCanExecuteChangedFor(nameof(PractiseCommand), nameof(PerformCommand), nameof(UnlockCommand), nameof(RemoveCommand),
        nameof(MoveUpCommand), nameof(MoveDownCommand), nameof(ShowInLibraryItemCommand), nameof(ClearHistoryCommand))]
    private StepRow? _selectedStep;

    partial void OnSelectedStepChanged(StepRow? value) => _ = LoadDetailAsync(value);

    /// <summary>The selected exercise has a practice history to clear (#210).</summary>
    public bool CanClearHistory => HistoryClearing.HasHistory(SelectedStep?.Entry);

    /// <summary>Clears the selected exercise's practice history after asking (#210): its course progress starts again.</summary>
    [RelayCommand(CanExecute = nameof(CanClearHistory))]
    private async Task ClearHistory()
    {
        if (SelectedStep is { } step)
            await HistoryClearing.ClearAsync(_dialogs, _library, step.Entry);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewSong), nameof(ExerciseDescription), nameof(HasExerciseDescription), nameof(ContinueBpm), nameof(ContinueText))]
    [NotifyCanExecuteChangedFor(nameof(PractiseCommand), nameof(PerformCommand))]
    private Song? _selectedSong;

    /// <summary>What the selected exercise trains and what to look out for (#56; the starter exercises have one).</summary>
    public string ExerciseDescription => SelectedSong?.Metadata.Description ?? "";

    public bool HasExerciseDescription => ExerciseDescription.Length > 0;

    /// <summary>The first bar of the exercise, as in the library's detail panel.</summary>
    public Song? PreviewSong => SelectedSong is { } s ? s with { Measures = [.. s.Measures.Take(1)], Sections = [] } : null;

    public bool IsTechnique => SelectedStep?.Entry.Type == LibraryItemType.Technique;
    public bool IsLocked => SelectedStep?.IsLocked ?? false;

    public string GoalText => SelectedStep?.Entry.GoalTempo is { } goal ? string.Format(CultureInfo.CurrentCulture, GoalFormat, goal) : Strings.CoursesNoGoal;

    public string BestCleanText => SelectedStep?.Entry.BestCleanBpm is { } best
        ? string.Format(CultureInfo.CurrentCulture, BestCleanFormat, best) : Strings.LibraryNotStarted;

    /// <summary>"Best grade B · an A passes" (the course rule, #54).</summary>
    public string GradeText => string.Format(CultureInfo.CurrentCulture, GradeFormat, SelectedStep?.Entry.BestGrade?.ToString() ?? "—", CoursePath.Required);

    public string PassRuleText => SelectedStep?.Entry.PassRule is { } rule
        ? string.Format(CultureInfo.CurrentCulture, PassRuleFormat, rule.MinAccuracy * 100, rule.MaxMissed, rule.Runs) : "";

    public string StrictnessText => SelectedStep?.Entry.Strictness switch
    {
        Strictness.Lenient => Strings.PlayLenient,
        Strictness.Strict => Strings.PlayStrict,
        _ => Strings.LibraryStrictnessByType,
    };

    /// <summary>"Locked: pass "Single strokes" first, or unlock it anyway."</summary>
    public string LockedText => SelectedStep is { IsLocked: true } step && Steps.LastOrDefault(s => s.Number < step.Number && !s.IsDone) is { } before
        ? string.Format(CultureInfo.CurrentCulture, LockedFormat, before.Title) : "";

    /// <summary>The tempo practice continues at: the best clean tempo so far, else the exercise's own tempo.</summary>
    /// <summary>Where practice starts (owner, #56): 60 BPM, or one step above the best clean tempo; the play view starts there too.</summary>
    public int? ContinueBpm => SelectedStep?.Entry is { } entry && (entry.GoalTempo ?? SelectedSong?.InitialTempoBpm) is { } goal
        ? TempoTrainer.ExerciseStart(entry.BestCleanBpm, goal) : null; // without a goal: the exercise's tempo, as in the play view

    public string ContinueText => SelectedStep?.Entry.BestCleanBpm is not null && ContinueBpm is { } bpm
        ? string.Format(CultureInfo.CurrentCulture, ContinueFormat, bpm) : Strings.CoursesStart;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private CourseAddChoice? _selectedAddChoice;

    /// <summary>Library calls in flight; the dev bridge waits for them before a screenshot.</summary>
    public bool IsLoading => _loading > 0;

    private int _loading;

    public async Task RefreshAsync()
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        IReadOnlyList<CourseEntry> courses;
        IReadOnlyList<LibraryEntry> entries;
        IReadOnlyList<BookEntry> books;
        _loading++;
        try
        {
            courses = await _library.CoursesAsync();
            entries = await _library.ListAsync();
            books = await _library.BooksAsync();
        }
        finally
        {
            _loading--;
        }
        lock (Courses)
        {
            if (version < _shownVersion)
                return;
            _shownVersion = version;
            (_courses, _entries, _books) = (courses, entries, books);
            var selected = SelectedCourse?.Id;
            var open = OpenBook?.Key;
            _filling = true;
            try
            {
                Groups.Clear();
                // Books first (the built-in one on top), then my courses, which stay on the shelf while empty (a new course goes there).
                foreach (var book in _books.Cast<BookEntry?>().Append(null))
                {
                    var rows = _courses.Where(c => book is null ? _books.All(b => b.Id != c.BookId) : c.BookId == book.Id)
                        .Select(c => new CourseRow(c, States(c).Count(s => s == StepState.Done))).ToList();
                    if (rows.Count > 0 || book is null)
                        Groups.Add(new BookGroup(book, rows));
                }
                // The open book stays open (a removed one goes back to the shelf).
                OpenBook = open is null ? null : Groups.FirstOrDefault(g => g.Key == open);
            }
            finally
            {
                _filling = false;
            }
            ShowBook(OpenBook, selected);
        }
    }

    /// <summary>Shows a course (#201: in its book, which opens).</summary>
    public Task SelectCourseAsync(int id)
    {
        if (Groups.FirstOrDefault(g => g.Courses.Any(c => c.Id == id)) is { } book)
        {
            if (book != OpenBook)
            {
                _filling = true;
                OpenBook = book;
                _filling = false;
            }
            ShowBook(book, id);
        }
        return Task.CompletedTask;
    }

    private IReadOnlyList<StepState> States(CourseEntry course) =>
        CoursePath.States(course.Steps.Select(s => (Entry(s.ItemId)?.BestGrade, s.UnlockedManually)).ToList());

    private LibraryEntry? Entry(int id) => _entries.FirstOrDefault(e => e.Id == id);

    private void FillSteps(bool keepStep)
    {
        var selectedStep = keepStep ? SelectedStep?.Step.Id : null;
        Steps.Clear();
        AddChoices.Clear();
        if (SelectedCourse?.Course is { } course)
        {
            var states = States(course);
            for (var i = 0; i < course.Steps.Count; i++)
                if (Entry(course.Steps[i].ItemId) is { } entry)
                    Steps.Add(new StepRow(course.Steps[i], i + 1, entry, states[i]));
            var inCourse = course.Steps.Select(s => s.ItemId).ToHashSet();
            foreach (var entry in _entries.Where(e => !inCourse.Contains(e.Id) && !e.IsBundled) // the library's items, not the starter courses'
                         .OrderBy(e => e.Type != LibraryItemType.Technique).ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase))
                AddChoices.Add(new CourseAddChoice(entry.Id, entry.Type == LibraryItemType.Technique ? entry.Title : $"{entry.Title} ({Strings.TypeSong})"));
        }
        SelectedAddChoice = null;
        OnPropertyChanged(nameof(HasSteps));
        SelectedStep = Steps.FirstOrDefault(s => s.Step.Id == selectedStep) ?? Steps.FirstOrDefault(s => s.IsCurrent) ?? Steps.FirstOrDefault();
    }

    private async Task LoadDetailAsync(StepRow? step)
    {
        var version = ++_detailVersion;
        if (step is null)
        {
            SelectedSong = null;
            return;
        }
        if (SelectedSong is not null && SelectedSong.Metadata.Title != step.Title)
            SelectedSong = null; // no preview of the previous exercise while this one loads
        Song? song;
        _loading++;
        try
        {
            song = await _library.LoadAsync(step.Entry.Id);
        }
        finally
        {
            _loading--;
        }
        if (version == _detailVersion)
            SelectedSong = song;
    }

    /// <summary>
    /// Imports a book file (#143): says what it holds (name, version, courses, author) and asks before anything is added; a book of
    /// the same id is updated. Returns whether the book was installed.
    /// </summary>
    public async Task<bool> ImportBookAsync(string path)
    {
        CourseBook book;
        try
        {
            await using var file = File.OpenRead(path);
            book = BookFile.Read(file);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await _dialogs.AskAsync(new DialogRequest(Strings.BooksImportTitle,
                string.Format(CultureInfo.CurrentCulture, ImportFailedFormat, Path.GetFileName(path), e.Message), Strings.DialogOk, null, ""));
            return false;
        }
        var known = (await _library.BooksAsync()).FirstOrDefault(b => b.Key == book.Key);
        if (known is { IsBuiltIn: true })
        {
            await _dialogs.AskAsync(new DialogRequest(Strings.BooksImportTitle, Strings.BooksImportBuiltIn, Strings.DialogOk, null, ""));
            return false;
        }
        var author = book.Author.Length > 0 ? " " + string.Format(CultureInfo.CurrentCulture, ByFormat, book.Author) : "";
        var message = known is null
            ? string.Format(CultureInfo.CurrentCulture, ImportAddFormat, book.Name, book.Version, book.Courses.Count, book.ExerciseCount, author)
            : known.Version < book.Version
                ? string.Format(CultureInfo.CurrentCulture, ImportUpdateFormat, book.Name, known.Version, book.Version, book.Courses.Count)
                : string.Format(CultureInfo.CurrentCulture, ImportAgainFormat, book.Name, known.Version, book.Version);
        if (await _dialogs.AskAsync(new DialogRequest(Strings.BooksImportTitle, message, known is null ? Strings.BooksAdd : Strings.BooksUpdate, null,
                Strings.DialogCancel)) != DialogChoice.Primary)
            return false;
        var installed = await _library.InstallBookAsync(book);
        await RefreshAsync();
        OpenBook = Groups.FirstOrDefault(g => g.Book?.Id == installed.BookId) ?? OpenBook; // #201: the book opens
        return true;
    }

    /// <summary>Removes an imported book with its courses after asking (#143); the progress of its exercises stays.</summary>
    [RelayCommand]
    private async Task RemoveBook(BookGroup? group)
    {
        if (group?.Book is not { IsBuiltIn: false } book)
            return;
        var choice = await _dialogs.AskAsync(new DialogRequest(Strings.BooksRemoveTitle,
            string.Format(CultureInfo.CurrentCulture, RemoveBookFormat, book.Name, group.Courses.Count), Strings.BooksRemove, null, Strings.DialogCancel));
        if (choice == DialogChoice.Primary)
            await _library.RemoveBookAsync(book.Id);
    }

    [RelayCommand]
    private async Task NewCourse()
    {
        var id = await _library.CreateCourseAsync(Strings.CoursesNewName);
        await RefreshAsync();
        await SelectCourseAsync(id);
        FocusRequested?.Invoke(this, "name");
    }

    /// <summary>Asks the view to focus a field: "name" (the course name).</summary>
    public event EventHandler<string>? FocusRequested;

    [RelayCommand(CanExecute = nameof(CanEditCourse))]
    private async Task DeleteCourse()
    {
        if (SelectedCourse is not { } course || IsBookCourse)
            return;
        var choice = await _dialogs.AskAsync(new DialogRequest(Strings.CoursesDeleteTitle,
            string.Format(CultureInfo.CurrentCulture, DeleteFormat, course.Name), Strings.LibraryDelete, null, Strings.DialogCancel));
        if (choice == DialogChoice.Primary)
            await _library.DeleteCourseAsync(course.Id);
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task Add()
    {
        if (SelectedCourse is { } course && SelectedAddChoice is { } choice)
            await _library.AddToCourseAsync(course.Id, choice.ItemId);
    }

    private bool CanAdd() => CanEditCourse && SelectedAddChoice is not null;

    private bool CanRemove() => HasStep && CanEditCourse;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task Remove()
    {
        if (SelectedStep is { } step)
            await _library.RemoveFromCourseAsync(step.Step.Id);
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private async Task MoveUp()
    {
        if (SelectedStep is { } step)
            await _library.MoveInCourseAsync(step.Step.Id, -1);
    }

    private bool CanMoveUp() => CanEditCourse && SelectedStep is { Number: > 1 };

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private async Task MoveDown()
    {
        if (SelectedStep is { } step)
            await _library.MoveInCourseAsync(step.Step.Id, 1);
    }

    private bool CanMoveDown() => CanEditCourse && SelectedStep is { } step && step.Number < Steps.Count;

    /// <summary>"Unlock anyway" (mockup 06).</summary>
    [RelayCommand(CanExecute = nameof(IsLocked))]
    private async Task Unlock()
    {
        if (SelectedStep is { IsLocked: true } step)
            await _library.UnlockAsync(step.Step.Id);
    }

    /// <summary>"Continue at 96 BPM": practise the exercise from its best clean tempo.</summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    private void Practise()
    {
        if (SelectedStep is { } step && SelectedSong is { } song)
            _play?.Invoke(song, step.Entry, ContinueBpm, false);
    }

    /// <summary>Perform at the goal tempo (#40): an A or better passes the exercise.</summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    private void Perform()
    {
        if (SelectedStep is { } step && SelectedSong is { } song)
            _play?.Invoke(song, step.Entry, null, true);
    }

    private bool CanPlay() => _play is not null && SelectedStep is { IsLocked: false } && SelectedSong is not null;

    /// <summary>Shows an exercise of the library there (set by the main window).</summary>
    public Func<int, Task>? ShowInLibrary { get; set; }

    [RelayCommand(CanExecute = nameof(CanShowInLibrary))]
    private async Task ShowInLibraryItem()
    {
        if (SelectedStep is { } step && ShowInLibrary is { } show)
            await show(step.Entry.Id);
    }
}
