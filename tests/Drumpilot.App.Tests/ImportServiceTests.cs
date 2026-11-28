using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#32: the import pipeline as the app uses it.</summary>
public sealed class ImportServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;
    private readonly ImportService _import;

    public ImportServiceTests()
    {
        _library = TestLibrary.Create(_dir);
        _import = new ImportService(_library);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private static string Fixture => Path.Combine(FindRoot(), "testdata", "public", "import", "drums-and-piano.musicxml");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Drumpilot.slnx")))
            dir = dir.Parent;
        return dir!.FullName;
    }

    [Fact]
    public async Task A_file_is_read_stored_with_its_original_and_recognised_the_next_time()
    {
        var first = await _import.OpenAsync(Fixture);
        first.IsOk.ShouldBeTrue();
        first.ExistingItem.ShouldBeNull();
        first.File!.DrumTrack.ShouldBe(1);

        var id = await _import.AddAsync(first.File, new Song { Metadata = new SongMetadata(first.File.Title), Measures = [new Measure()] }, LibraryItemType.Song);
        (await _library.FindAsync(id))!.SourceFormat.ShouldBe("musicxml");

        var again = await _import.OpenAsync(Fixture);
        again.ExistingItem.ShouldBe(id); // the review can say "already in the library"
    }

    [Fact]
    public async Task Errors_come_back_as_text()
    {
        Directory.CreateDirectory(_dir);
        var broken = Path.Combine(_dir, "broken.gp5");
        await File.WriteAllBytesAsync(broken, [1, 2, 3, 4, 5, 6, 7, 8], TestContext.Current.CancellationToken);
        var result = await _import.OpenAsync(broken);
        result.IsOk.ShouldBeFalse();
        result.Error.ShouldStartWith("broken.gp5 could not be read");
        (await _import.OpenAsync(Path.Combine(_dir, "missing.gp5"))).Error!.ShouldContain("could not be opened");
    }
}
