using Drumpilot.App.Services;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#63: attaching a backing track keeps a copy in the data folder.</summary>
public sealed class BackingTrackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly LibraryService _library;

    public BackingTrackTests() => _library = TestLibrary.Create(_dir);

    public void Dispose() => TempDirectory.Delete(_dir);

    private Task<int> Song(string title) =>
        _library.AddAsync(new Song { Metadata = new SongMetadata(title), Measures = [SampleSongs.Groove()] }, LibraryItemType.Song);

    [Fact]
    public async Task A_recording_is_copied_once_and_removed_with_its_last_song()
    {
        var source = Path.Combine(_dir, "My Song.mp3");
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(source, [1, 2, 3, 4], TestContext.Current.CancellationToken);
        var (a, b) = (await Song("A"), await Song("B"));
        (await _library.AttachBackingAsync(a, source)).ShouldBeTrue();
        (await _library.AttachBackingAsync(b, source)).ShouldBeTrue();
        var backing = (await _library.FindAsync(a))!.Backing!;
        backing.Name.ShouldBe("My Song.mp3");
        backing.File.ShouldStartWith("media/backing/");
        backing.File.ShouldEndWith(".mp3");
        (await _library.FindAsync(b))!.Backing!.File.ShouldBe(backing.File); // the same recording is kept once
        var copy = _library.MediaPath(backing.File);
        File.ReadAllBytes(copy).ShouldBe([1, 2, 3, 4]);

        (await _library.SetBackingOffsetAsync(a, 1250)).ShouldBeTrue();
        (await _library.FindAsync(a))!.Backing!.OffsetMs.ShouldBe(1250);

        await _library.RemoveBackingAsync(a);
        File.Exists(copy).ShouldBeTrue(); // B still uses it
        (await _library.FindAsync(a))!.Backing.ShouldBeNull();
        await _library.RemoveBackingAsync(b);
        File.Exists(copy).ShouldBeFalse();
    }

    [Fact]
    public async Task A_recording_goes_with_the_last_song_deleted()
    {
        // #235: deleting a song left its recording in the data folder for good.
        var source = Path.Combine(_dir, "My Song.mp3");
        Directory.CreateDirectory(_dir);
        await File.WriteAllBytesAsync(source, [1, 2, 3, 4], TestContext.Current.CancellationToken);
        var (a, b) = (await Song("A"), await Song("B"));
        await _library.AttachBackingAsync(a, source);
        await _library.AttachBackingAsync(b, source);
        var copy = _library.MediaPath((await _library.FindAsync(a))!.Backing!.File);
        Directory.GetFiles(Path.GetDirectoryName(copy)!).ShouldBe([copy]); // no partial copy left

        (await _library.DeleteAsync(a)).ShouldBeTrue();
        File.Exists(copy).ShouldBeTrue(); // B still uses it
        (await _library.DeleteAsync(b)).ShouldBeTrue();
        File.Exists(copy).ShouldBeFalse();
        File.Exists(source).ShouldBeTrue(); // the player's own file is not touched
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // MediaFoundation
    public async Task The_drums_are_removed_once_per_recording_and_go_with_it()
    {
        // #68: the drumless version belongs to the recording (both songs share it) and is deleted with the recording's last song.
        Directory.CreateDirectory(_dir);
        var source = Path.Combine(_dir, "Take.wav");
        Drumpilot.Audio.Stems.Drumless.Write(source, [.. Enumerable.Range(0, 2 * 4410).Select(i => (float)Math.Sin(i * 0.01) * 0.5f)], 44100);
        var (a, b) = (await Song("A"), await Song("B"));
        await _library.AttachBackingAsync(a, source);
        await _library.AttachBackingAsync(b, source);
        var backing = (await _library.FindAsync(a))!.Backing!;
        _library.DrumlessOf(backing).ShouldBeNull();

        var progress = new List<double>();
        using var separator = new HalfDrums();
        var stored = await _library.RemoveDrumsAsync(a, separator, new Collect(progress), TestContext.Current.CancellationToken);
        stored.ShouldBe(_library.MediaPath(backing.File)[..^4] + ".nodrums.demucs.wav");
        progress.ShouldBe([1]);
        _library.DrumlessOf((await _library.FindAsync(b))!.Backing!).ShouldBe((stored!, "demucs")); // the same recording

        await _library.RemoveBackingAsync(a);
        File.Exists(stored).ShouldBeTrue(); // B still uses the recording
        await _library.RemoveBackingAsync(b);
        File.Exists(stored).ShouldBeFalse();
        (await _library.RemoveDrumsAsync(b, separator, cancel: TestContext.Current.CancellationToken)).ShouldBeNull(); // no recording
    }

    private sealed class HalfDrums : Drumpilot.Audio.Stems.IDrumSeparator
    {
        public string Key => "demucs";

        public float[] RemoveDrums(float[] stereo, IProgress<double>? progress = null, CancellationToken cancel = default)
        {
            progress?.Report(1);
            return [.. stereo.Select(v => v / 2)];
        }

        public void Dispose()
        {
        }
    }

    private sealed class Collect(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
