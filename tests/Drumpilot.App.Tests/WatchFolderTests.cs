using Drumpilot.App.Services;
using Drumpilot.Data;
using Drumpilot.Notation.Import;

namespace Drumpilot.App.Tests;

/// <summary>#121: watch folders — new, imported, changed, removed and dismissed files, and "Add all ready".</summary>
public sealed class WatchFolderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly string _folder;
    private readonly LibraryService _library;
    private readonly ImportService _import;
    private readonly WatchFolderService _watch;

    public WatchFolderTests()
    {
        _folder = Path.Combine(_dir, "tabs");
        Directory.CreateDirectory(_folder);
        _library = TestLibrary.Create(_dir);
        _import = new ImportService(_library);
        _watch = new WatchFolderService(_library, _import, new SettingsStore(Path.Combine(_dir, "settings.json")));
    }

    public void Dispose()
    {
        _watch.Dispose();
        TempDirectory.Delete(_dir);
    }

    private static string Fixture
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir!.FullName, "Drumpilot.slnx")))
                dir = dir.Parent;
            return Path.Combine(dir.FullName, "testdata", "public", "import", "drums-and-piano.musicxml");
        }
    }

    private string Copy(string name)
    {
        var path = Path.Combine(_folder, name);
        File.Copy(Fixture, path, overwrite: true);
        return path;
    }

    // The fixture's conga has no voice: remembering one (#122) makes the file ready to add without a review.
    private Task RememberCongaAsync() => _import.RememberAsync(new Dictionary<int, DrumSound?> { [63] = new(Core.Music.DrumInstrument.Tom1) });

    [Fact]
    public async Task New_files_wait_for_review_and_other_files_are_not_listed()
    {
        var path = Copy("song.musicxml");
        await File.WriteAllTextAsync(Path.Combine(_folder, "notes.txt"), "not music", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(_folder, "sub"));
        File.Copy(Fixture, Path.Combine(_folder, "sub", "deeper.musicxml"));

        await _watch.SetFoldersAsync([_folder, _folder.ToUpperInvariant()]);
        _watch.Folders.Count.ShouldBe(1);
        _watch.Pending.Select(e => (e.Path, e.State, e.IsChanged)).ShouldBe([(path, WatchState.ToReview, false)]);
    }

    [Fact]
    public async Task Add_all_ready_adds_files_without_open_questions_and_links_copies_of_imported_files()
    {
        Copy("song.musicxml");
        await _watch.SetFoldersAsync([_folder]);
        (await _watch.AddAllReadyAsync()).ShouldBe(new AddAllResult(0, 1, 0)); // the conga needs a decision

        await RememberCongaAsync();
        (await _watch.AddAllReadyAsync()).ShouldBe(new AddAllResult(1, 0, 0));
        _watch.Pending.ShouldBeEmpty();
        var item = _watch.Entries.Single().LibraryItemId!.Value;
        var song = (await _library.LoadAsync(item))!;
        (song.Metadata.Title, song.Measures.Count).ShouldBe(("Import Test", 2));

        Copy("same content.musicxml"); // the same file under another name is already in the library
        await _watch.ScanAsync();
        _watch.Pending.ShouldBeEmpty();
        _watch.Entries.Select(e => e.LibraryItemId).ShouldBe([item, item]);
    }

    [Fact]
    public async Task A_changed_file_is_listed_as_changed_and_a_removed_file_keeps_its_item()
    {
        var path = Copy("song.musicxml");
        await _watch.SetFoldersAsync([_folder]);
        await RememberCongaAsync();
        await _watch.AddAllReadyAsync();
        var item = _watch.Entries.Single().LibraryItemId;

        await File.AppendAllTextAsync(path, "\n<!-- a newer version -->\n", TestContext.Current.CancellationToken);
        await _watch.ScanAsync();
        _watch.Pending.Single().IsChanged.ShouldBeTrue();
        _watch.Pending.Single().LibraryItemId.ShouldBe(item);
        (await _watch.AddAllReadyAsync()).ShouldBe(new AddAllResult(0, 1, 0)); // changed files always get their review

        File.Delete(path);
        await _watch.ScanAsync();
        _watch.Entries.ShouldBeEmpty();
        (await _library.FindAsync(item!.Value)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Dismissed_files_come_back_when_they_change_and_unreadable_files_say_why()
    {
        var path = Copy("song.musicxml");
        await File.WriteAllBytesAsync(Path.Combine(_folder, "broken.gp5"), [1, 2, 3, 4, 5, 6, 7, 8], TestContext.Current.CancellationToken);
        await _watch.SetFoldersAsync([_folder]);
        await _watch.DismissAsync(path);
        _watch.Pending.Select(e => Path.GetFileName(e.Path)).ShouldBe(["broken.gp5"]);

        (await _watch.AddAllReadyAsync()).ShouldBe(new AddAllResult(0, 0, 1));
        _watch.Pending.Single().Error!.ShouldStartWith("broken.gp5 could not be read");

        await File.AppendAllTextAsync(path, "\n<!-- edited -->\n", TestContext.Current.CancellationToken);
        await _watch.ScanAsync();
        _watch.Pending.Select(e => Path.GetFileName(e.Path)).ShouldBe(["song.musicxml", "broken.gp5"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_folder_that_is_not_there_keeps_its_files_and_does_not_stop_the_others()
    {
        // #235: a USB stick pulled out and put back: its dismissed file came back as new.
        var stick = Path.Combine(_dir, "stick");
        Directory.CreateDirectory(stick);
        var (dismissed, open) = (Path.Combine(stick, "dismissed.musicxml"), Path.Combine(stick, "open.musicxml"));
        File.Copy(Fixture, dismissed);
        File.Copy(Fixture, open);
        await _watch.SetFoldersAsync([stick, _folder]);
        await _watch.DismissAsync(dismissed);

        Directory.Move(stick, stick + "-out");
        Copy("song.musicxml");
        await _watch.ScanAsync();
        _watch.Pending.Select(e => Path.GetFileName(e.Path)).ShouldBe(["song.musicxml"]);

        Directory.Move(stick + "-out", stick);
        await _watch.ScanAsync();
        _watch.Pending.Select(e => Path.GetFileName(e.Path)).ShouldBe(["open.musicxml", "song.musicxml"], ignoreOrder: true);
    }

    [Fact]
    public async Task Removing_a_folder_drops_its_files_from_the_list()
    {
        Copy("song.musicxml");
        await _watch.SetFoldersAsync([_folder]);
        await _watch.SetFoldersAsync([]);
        _watch.Entries.ShouldBeEmpty();
    }
}
