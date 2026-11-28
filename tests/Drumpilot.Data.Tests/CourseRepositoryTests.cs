using Drumpilot.Core.Music;
using Microsoft.Data.Sqlite;

namespace Drumpilot.Data.Tests;

/// <summary>#54: courses and the order of their exercises.</summary>
public sealed class CourseRepositoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "data", DrumpilotDb.FileName);

    public CourseRepositoryTests() => DrumpilotDb.Migrate(DbPath);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private CourseRepository Courses => new(DbPath);
    private LibraryRepository Library => new(DbPath);

    private int Item(string title) => Library.Add(new Song { Metadata = new SongMetadata(title), Measures = [SampleSongs.Groove()] }, LibraryItemType.Technique, 100);

    [Fact]
    public void Exercises_are_added_in_order_once_and_can_be_moved_and_removed()
    {
        var (a, b, c) = (Item("A"), Item("B"), Item("C"));
        var id = Courses.Create("  Hands 1 ");
        Courses.Add(id, a).ShouldBeTrue();
        Courses.Add(id, b).ShouldBeTrue();
        Courses.Add(id, c).ShouldBeTrue();
        Courses.Add(id, a).ShouldBeFalse(); // already in the course
        Courses.Add(id, 999).ShouldBeFalse();

        var course = Courses.List().Single();
        course.Name.ShouldBe("Hands 1");
        course.Steps.Select(s => s.ItemId).ShouldBe([a, b, c]);

        Courses.Move(course.Steps[2].Id, -1).ShouldBeTrue();
        Courses.Move(course.Steps[0].Id, -1).ShouldBeFalse(); // already first
        Courses.List().Single().Steps.Select(s => s.ItemId).ShouldBe([a, c, b]);

        Courses.Remove(course.Steps[0].Id).ShouldBeTrue();
        Courses.Add(id, a).ShouldBeTrue(); // back at the end
        Courses.List().Single().Steps.Select(s => s.ItemId).ShouldBe([c, b, a]);
    }

    [Fact]
    public void Unlock_rename_and_delete()
    {
        var a = Item("A");
        var id = Courses.Create("Groove Basics");
        Courses.Add(id, a);
        var step = Courses.List().Single().Steps.Single();
        step.UnlockedManually.ShouldBeFalse();
        Courses.Unlock(step.Id).ShouldBeTrue();
        Courses.List().Single().Steps.Single().UnlockedManually.ShouldBeTrue();

        Courses.Rename(id, " ").ShouldBeFalse();
        Courses.Rename(id, "Grooves").ShouldBeTrue();
        Courses.List().Single().Name.ShouldBe("Grooves");

        Courses.Delete(id).ShouldBeTrue();
        Courses.List().ShouldBeEmpty();
        Library.Find(a).ShouldNotBeNull(); // the exercise stays in the library
    }

    [Fact]
    public void Deleting_a_library_item_takes_it_out_of_its_courses()
    {
        var (a, b) = (Item("A"), Item("B"));
        var id = Courses.Create("C");
        Courses.Add(id, a);
        Courses.Add(id, b);
        Library.Delete(a).ShouldBeTrue();
        Courses.List().Single().Steps.Select(s => s.ItemId).ShouldBe([b]);
    }
}
