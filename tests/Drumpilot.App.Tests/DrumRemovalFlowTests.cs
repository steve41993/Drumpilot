using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio.Stems;
using Drumpilot.Core.Music;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#157: removing the drums from the library, following it, and the recording's drums as a level of the song's mix.</summary>
public sealed class DrumRemovalFlowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly MainWindowViewModel _main;

    public DrumRemovalFlowTests()
    {
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _store.Save(new AppSettings { Audio = new() { Driver = "Fake" } });
        _main = new MainWindowViewModel(new SettingsPageViewModel(_store, _ => { }, new FakeAudioOutput(), new FakeMidiInput(), new MemoryDeviceStore()),
            new CommandRegistry(), TestLibrary.Create(_dir));
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A song with a three-second recording attached: a chord with a noise burst every half second.
    private async Task<int> SongWithRecordingAsync()
    {
        Directory.CreateDirectory(_dir);
        var wav = Path.Combine(_dir, "Take.wav");
        var random = new Random(3);
        var samples = new float[2 * 3 * 44100];
        for (var i = 0; i < samples.Length / 2; i++)
        {
            var t = i / 44100.0;
            var value = 0.2 * Math.Sin(2 * Math.PI * 220 * t) + 0.4 * (random.NextDouble() * 2 - 1) * Math.Exp(-(i % 22050) / 1300.0);
            samples[2 * i] = samples[2 * i + 1] = (float)value;
        }
        Drumless.Write(wav, samples, 44100);
        var id = await _main.LibraryService.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        (await _main.LibraryService.AttachBackingAsync(id, wav)).ShouldBeTrue();
        return id;
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task An_own_drumless_file_that_cannot_be_decoded_says_so_in_the_library()
    {
        // #235: the error ended the app.
        var id = await SongWithRecordingAsync();
        await _main.Library.RefreshAsync();
        _main.Library.Selected = _main.Library.Items.Single(r => r.Id == id);
        var broken = Path.Combine(_dir, "broken.mp3");
        await File.WriteAllTextAsync(broken, "not audio", Ct);
        await _main.Library.UseOwnDrumlessAsync(broken);
        _main.IsDrumlessAlignOpen.ShouldBeFalse();
        _main.Library.BackingStatus.ShouldNotBeEmpty();
        var recording = _main.LibraryService.MediaPath((await _main.LibraryService.FindAsync(id))!.Backing!.File);
        Drumless.Own(recording).ShouldBeNull(); // not kept
        await _main.Library.UseOwnDrumlessAsync(Path.Combine(_dir, "missing.mp3"));
        _main.IsDrumlessAlignOpen.ShouldBeFalse();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_drums_are_removed_from_the_library_and_come_back_as_a_level_in_the_mixer()
    {
        var id = await SongWithRecordingAsync();
        var library = _main.Library;
        await library.RefreshAsync();
        library.Selected = library.Items.Single(r => r.Id == id);
        (library.DrumsText, library.RemoveDrumsLabel).ShouldBe(("The recording still has its drums.", "Remove drums"));
        library.RemoveDrumsTip.ShouldStartWith("With the built-in Spleeter");

        await library.RemoveDrumsCommand.ExecuteAsync(null); // the bundled Spleeter, for real
        library.DrumsText.ShouldStartWith("Drums removed (Spleeter, basic)");
        library.RemoveDrumsLabel.ShouldBe("Remove drums again");
        library.IsRemovingDrums.ShouldBeFalse();

        // The play view loads both versions; the mixer gets the recording's drums at 0 % (owner), a level of the song's mix.
        _main.OpenPlay((await _main.LibraryService.LoadAsync(id))!, "Song", LibraryItemType.Song, PlayItem.From((await _main.LibraryService.FindAsync(id))!));
        var play = _main.Play;
        await Eventually.True(() => play.Audio.Backing is { HasDrumless: true } && play.Mixer.Strips.Any(s => s.Name == "Rec. drums"));
        var drums = play.Mixer.Strips.Single(s => s.Name == "Rec. drums");
        (drums.Volume, drums.HasMute, drums.CanSolo).ShouldBe((0, true, true)); // #166: mute and solo like every strip
        // #166: the recording's drums are a channel of their own, independent of the backing channel, which plays the rest.
        play.Audio.Backing!.DrumLevel.ShouldBe(0); // the backing channel: the recording without its drums
        var channels = play.Audio.Engine!.Mixer.Channels;
        var (backingChannel, drumsChannel) = (channels.Single(c => c.Name == "Backing"), channels.Single(c => c.Name == "Rec. drums"));
        drumsChannel.Volume.ShouldBe(0);
        drums.Volume = 20;
        drumsChannel.Volume.ShouldBe(0.2f, 1e-6f);
        play.Audio.Backing.DrumLevel.ShouldBe(0); // the backing stays as it is
        var saved = await Eventually.Value(async () => (await _main.LibraryService.FindAsync(id))!.Mix is { BackingDrums: 0.2 } mix ? mix : null);
        saved!.BackingDrums.ShouldBe(0.2); // saved with the song

        var backing = play.Mixer.Strips.Single(s => s.Name == "Backing");
        backing.Volume = 50;
        backingChannel.Volume.ShouldBe(0.5f, 1e-6f); // independent
        drumsChannel.Volume.ShouldBe(0.2f, 1e-6f);
        drums.IsMuted = true; // muted, the level stays
        (drumsChannel.Muted, drums.Volume, backingChannel.Muted).ShouldBe((true, 20.0, false));
        (await Eventually.Value(async () => (await _main.LibraryService.FindAsync(id))!.Mix is { BackingDrumsMuted: true } mix ? mix : null)).ShouldNotBeNull();
        drums.IsMuted = false;
        drums.IsSolo = true;
        (drumsChannel.Solo, backingChannel.Solo).ShouldBe((true, false));
        drums.IsSolo = false;
        backing.IsSolo = true;
        (drumsChannel.Solo, backingChannel.Solo).ShouldBe((false, true));
        backing.IsSolo = false;
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_editor_plays_the_recording_full_without_drums_or_only_its_drums()
    {
        // #158: the edited library song's recording plays with the editor; the switch needs the drumless version first.
        var id = await SongWithRecordingAsync();
        await _main.Library.RefreshAsync();
        var editor = _main.Editor;
        await editor.OpenAsync(id);
        _main.Navigate(3);
        var audio = _main.Play.Audio;
        await Eventually.True(() => editor.HasBacking && audio.Backing is not null);
        (editor.HasDrumless, editor.BackingPart, audio.BackingPart).ShouldBe((false, BackingPart.Full, BackingPart.Full));
        editor.CycleBackingPart(); // Ctrl+B: only Full until the drums are removed
        editor.BackingPart.ShouldBe(BackingPart.Full);

        await editor.RemoveDrumsCommand.ExecuteAsync(null); // the bundled Spleeter
        await Eventually.True(() => editor.HasDrumless && audio.Backing is { HasDrumless: true });
        editor.CycleBackingPart();
        (editor.BackingPart, audio.BackingPart, audio.Backing!.DrumLevel).ShouldBe((BackingPart.NoDrums, BackingPart.NoDrums, 0f));
        editor.CycleBackingPart();
        (audio.BackingPart, audio.Backing.DrumsOnly).ShouldBe((BackingPart.DrumsOnly, true));

        // Playing: the recording follows the song the editor plays.
        editor.PlayFromBarCommand.Execute(null);
        await Eventually.True(() => audio.IsPlaying);
        ReferenceEquals(audio.Song, audio.BackingSong).ShouldBeTrue();
        audio.Backing.Silent.ShouldBeFalse();
        audio.Stop();

        _main.Navigate(1); // outside the editor the switch does not apply
        (audio.BackingPart, audio.Backing.DrumsOnly).ShouldBe((BackingPart.Mix, false));
        _main.Navigate(3);
        audio.BackingPart.ShouldBe(BackingPart.DrumsOnly); // kept while the song is open
    }

    // Six seconds of "band": tones at irregular times (so the music lines up only one way), and the recording = band + drum hits.
    private static (float[] Band, float[] Recording) BandAndRecording()
    {
        var random = new Random(11);
        var events = Enumerable.Range(0, 20).Select(_ => (At: random.NextDouble() * 6, Pitch: 200 + random.Next(500))).ToList();
        var band = new float[2 * 6 * 44100];
        for (var i = 0; i < band.Length / 2; i++)
        {
            var t = i / 44100.0;
            var v = events.Where(e => t >= e.At && t < e.At + 0.3).Sum(e => 0.2 * Math.Sin(2 * Math.PI * e.Pitch * t) * Math.Exp(-(t - e.At) * 8));
            band[2 * i] = band[2 * i + 1] = (float)v;
        }
        var recording = band.Select((v, i) => v + (i / 2 % 22050 < 500 ? (float)(random.NextDouble() - 0.5) * 0.6f : 0)).ToArray();
        return (band, recording);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task An_own_drumless_file_is_lined_up_on_its_page_and_then_wins()
    {
        // #169: the user's file starts 0.25 s into the recording (e.g. from another upload); the page finds that, it can be nudged.
        Directory.CreateDirectory(_dir);
        var (band, recording) = BandAndRecording();
        var take = Path.Combine(_dir, "Take.wav");
        Drumless.Write(take, recording, 44100);
        var file = Path.Combine(_dir, "Take (UVR).wav");
        Drumless.Write(file, band.AsSpan(2 * 11025).ToArray(), 44100);
        var id = await _main.LibraryService.AddAsync(SampleSongs.RockGrooveWithFill(), LibraryItemType.Song);
        await _main.LibraryService.AttachBackingAsync(id, take);
        var library = _main.Library;
        await library.RefreshAsync();
        library.Selected = library.Items.Single(r => r.Id == id);
        (library.HasOwnDrumless, library.HasDrumless).ShouldBe((false, false));

        await library.UseOwnDrumlessAsync(file);
        _main.IsDrumlessAlignOpen.ShouldBeTrue();
        _main.CurrentPage.ShouldBe(_main.DrumlessAlign);
        var page = _main.DrumlessAlign;
        await Eventually.True(() => page.IsReady);
        page.OffsetMs.ShouldBe(250, 0.1);
        (page.DriftText, page.OffsetText).ShouldBe(("", $"Starts {0.25.ToString("0.000", System.Globalization.CultureInfo.CurrentCulture)} s into the recording"));
        page.SelectedPart.Part.ShouldBe(BackingPart.Both); // listening to both shows a misalignment as doubling
        page.NudgeCommand.Execute("-10");
        page.OffsetMs.ShouldBe(240, 0.1);
        page.NudgeCommand.Execute("10");
        await page.SaveCommand.ExecuteAsync(null);
        _main.IsDrumlessAlignOpen.ShouldBeFalse();
        library.DrumsText.ShouldStartWith("Drums removed (your own file)");
        (library.HasOwnDrumless, library.HasDrumless).ShouldBe((true, true));

        // Aligned again later: it opens where it was saved; Cancel keeps it.
        await library.AlignOwnDrumlessCommand.ExecuteAsync(null);
        await Eventually.True(() => page.IsReady);
        page.OffsetMs.ShouldBe(250, 0.1);
        page.CancelCommand.Execute(null);
        library.HasOwnDrumless.ShouldBeTrue();

        // A new file that is cancelled is dropped; the saved one is replaced by it only when saved.
        await library.UseOwnDrumlessAsync(file);
        await Eventually.True(() => page.IsReady);
        page.CancelCommand.Execute(null);
        library.HasOwnDrumless.ShouldBeFalse();

        await library.DeleteDrumlessCommand.ExecuteAsync(null);
        (library.HasDrumless, library.DrumsText).ShouldBe((false, "The recording still has its drums."));
    }

    [Fact]
    public async Task One_song_at_a_time_which_can_be_cancelled_and_says_why_it_failed()
    {
        var (a, b) = (await SongWithRecordingAsync(), await SongWithRecordingAsync());
        var started = new TaskCompletionSource();
        var service = new DrumRemovalService(_main.LibraryService, _store, _ => new Waiting(started));
        var finished = new List<int>();
        service.Finished += finished.Add;

        var run = service.RemoveDrumsAsync(a);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        (service.IsRunning, service.ItemId).ShouldBe((true, a));
        (await service.RemoveDrumsAsync(b)).ShouldBeFalse(); // busy
        service.Cancel();
        (await run).ShouldBeFalse();
        service.IsRunning.ShouldBeFalse();
        finished.ShouldBe([a]); // the refused one never started
        _main.LibraryService.DrumlessOf((await _main.LibraryService.FindAsync(a))!.Backing!).ShouldBeNull(); // nothing stored

        var failing = new DrumRemovalService(_main.LibraryService, _store, _ => throw new InvalidDataException("Not an HTDemucs model."));
        (await failing.RemoveDrumsAsync(a)).ShouldBeFalse();
        (failing.Error, failing.ErrorItemId, failing.IsRunning).ShouldBe(("Not an HTDemucs model.", a, false));

        // The settings choose the model: a user file means HTDemucs (here: not one, so it fails to load).
        var fake = Path.Combine(_dir, "model.onnx");
        await File.WriteAllBytesAsync(fake, [0], Ct);
        _main.Settings.Playback.DrumRemovalModelPath = fake;
        _main.Settings.Playback.DrumRemovalHighQuality = true;
        _store.Load().DrumRemoval.ShouldBe(new DrumRemovalSettings { ModelPath = fake, HighQuality = true });
        var real = new DrumRemovalService(_main.LibraryService, _store);
        (await real.RemoveDrumsAsync(a)).ShouldBeFalse();
        real.Error.ShouldContain("model.onnx");

        // #180: Auto-align's tolerance is a setting next to it (5–100 ms), and the alignment page uses it.
        _main.Align.ToleranceMs().ShouldBe(20);
        _main.Settings.Playback.AutoAlignToleranceMs = 10;
        (_store.Load().AutoAlignToleranceMs, _main.Align.ToleranceMs()).ShouldBe((10.0, 10.0));
        _main.Settings.Playback.AutoAlignToleranceMs = 500;
        _store.Load().AutoAlignToleranceMs.ShouldBe(100);
    }

    // Reports that it started and runs until cancelled.
    private sealed class Waiting(TaskCompletionSource started) : IDrumSeparator
    {
        public string Key => DrumModels.Demucs;

        public float[] RemoveDrums(float[] stereo, IProgress<double>? progress = null, CancellationToken cancel = default)
        {
            started.TrySetResult();
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                Thread.Sleep(5);
            }
        }

        public void Dispose()
        {
        }
    }
}
