using Drumpilot.Audio;
using Drumpilot.Core.Music;
using NAudio.Wave;

namespace Drumpilot.Audio.Tests;

/// <summary>#63: a backing track follows the song position.</summary>
public sealed class BackingTrackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private static readonly TempoMap Map = new Timeline(new Song { Metadata = new SongMetadata("t"), Measures = [new Measure()] }).TempoMap;

    public BackingTrackTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    // Frame n holds the value n (left) and -n (right).
    private static BackingTrack Ramp(int frames, int rate = 1000) =>
        new([.. Enumerable.Range(0, frames).SelectMany(n => new[] { (float)n, (float)-n })], rate);

    private static float[] Mix(BackingTrack track, long songFrame, int frames, bool playing = true)
    {
        var buffer = new float[2 * frames];
        track.Mix(buffer, new MixBlock(0, songFrame, playing, frames, track.SampleRate, Map));
        return buffer;
    }

    [Fact]
    public void The_song_position_plus_the_offset_picks_the_audio()
    {
        var track = Ramp(100);
        Mix(track, 10, 3).ShouldBe([10f, -10, 11, -11, 12, -12]);
        track.OffsetMs = 20; // 20 frames at 1 kHz: the audio has a lead-in
        Mix(track, 10, 2).ShouldBe([30f, -30, 31, -31]);
        Mix(track, -25, 2).ShouldBe([0f, 0, 0, 0]); // before the audio (count-in)
        Mix(track, 79, 2).ShouldBe([99f, -99, 0, 0]); // after its end: silence
        Mix(track, 10, 2, playing: false).ShouldBe([0f, 0, 0, 0]);
        track.Silent = true;
        Mix(track, 10, 2).ShouldBe([0f, 0, 0, 0]);
    }

    [Fact]
    public void The_drum_level_blends_the_recording_with_its_drumless_version()
    {
        // #157: frame n of the recording is n, of the drumless version 0: the level picks the share of the recording's drums.
        var recording = Enumerable.Range(0, 100).SelectMany(n => new[] { (float)n, (float)-n }).ToArray();
        var track = new BackingTrack(recording, 1000, new float[recording.Length - 2]); // a frame short: padded
        track.HasDrumless.ShouldBeTrue();
        Mix(track, 10, 2).ShouldBe([10f, -10, 11, -11]); // 1 until set: the recording as it is
        track.DrumLevel = 0;
        Mix(track, 10, 2).ShouldBe([0f, 0, 0, 0]);
        track.DrumLevel = 0.25f;
        Mix(track, 10, 2).ShouldBe([2.5f, -2.5f, 2.75f, -2.75f]);
        track.DrumLevel = 2;
        track.DrumLevel.ShouldBe(1); // clamped
        track.DrumsOnly = true; // #158: the recording less its drumless version (here: all of it)
        Mix(track, 10, 2).ShouldBe([10f, -10, 11, -11]);
        track.DrumsOnly = false;

        // A stretched copy blends with its stretched drumless copy.
        track.DrumLevel = 0;
        track.Use([.. recording.Select(v => v * 2)], 0.5, [.. recording.Select(v => v)]);
        Mix(track, 10, 1).ShouldBe([10f, -10]);
        track.DrumLevel = 1;
        Mix(track, 10, 1).ShouldBe([20f, -20]);
        Ramp(10).HasDrumless.ShouldBeFalse();
    }

    [Fact]
    public void The_recordings_drums_are_a_source_of_their_own()
    {
        // #166: frame n of the recording is 3n, of its drumless version n: the drums are 2n, a mixer source next to the track,
        // in step with it (offset, stretched copy, silence).
        var recording = Enumerable.Range(0, 100).SelectMany(n => new[] { 3f * n, -3f * n }).ToArray();
        var drumless = Enumerable.Range(0, 100).SelectMany(n => new[] { (float)n, (float)-n }).ToArray();
        var track = new BackingTrack(recording, 1000, drumless) { DrumLevel = 0 };
        float[] Drums(long songFrame, int frames)
        {
            var buffer = new float[2 * frames];
            track.DrumsPart.Mix(buffer, new MixBlock(0, songFrame, true, frames, track.SampleRate, Map));
            return buffer;
        }
        Mix(track, 10, 1).ShouldBe([10f, -10]); // the track: the recording without its drums
        Drums(10, 2).ShouldBe([20f, -20, 22, -22]);
        track.OffsetMs = 5;
        Drums(10, 1).ShouldBe([30f, -30]);
        track.Use([.. recording.Select(v => v)], 0.5, [.. drumless]); // a stretched copy: the drums of that copy
        Drums(10, 1).ShouldBe([40f, -40]); // song frame 10 + 5 / 0.5
        track.Silent = true;
        Drums(10, 1).ShouldBe([0f, 0]);
        Ramp(10).DrumsPart.ShouldNotBeNull(); // without a drumless version it stays silent
    }

    // Two seconds at 48 kHz: a 440 Hz tone with a loud click at 1 s.
    private static BackingTrack Tone()
    {
        const int rate = 48000;
        var samples = new float[2 * 2 * rate];
        for (var i = 0; i < 2 * rate; i++)
        {
            var value = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / rate));
            if (i is >= rate and < rate + 48)
                value = 0.95f;
            samples[2 * i] = samples[2 * i + 1] = value;
        }
        return new BackingTrack(samples, rate);
    }

    private static int Crossings(ReadOnlySpan<float> stereo, int from, int frames)
    {
        var count = 0;
        for (var i = from + 1; i < from + frames; i++)
            if (stereo[2 * (i - 1)] < 0 && stereo[2 * i] >= 0)
                count++;
        return count;
    }

    [Fact]
    public void Stretching_keeps_the_pitch_and_moves_the_beats()
    {
        // #65: at half the tempo the two seconds last four, the tone stays at 440 Hz, the click moves from 1 s to 2 s.
        var track = Tone();
        var slow = track.Stretch(0.5, cancel: TestContext.Current.CancellationToken);
        (slow.Length / 2.0 / 48000).ShouldBe(4, 0.05);
        Crossings(slow, 48000 / 2, 48000 / 2).ShouldBeInRange(215, 225); // half a second of 440 Hz, away from the click
        var click = Enumerable.Range(0, slow.Length / 2).MaxBy(i => slow[2 * i]);
        (click / 48000.0).ShouldBe(2, 0.012); // the beats stay with the song (Pro: Perfect ±15 ms)
        var slowest = track.Stretch(0.25, cancel: TestContext.Current.CancellationToken);
        (Enumerable.Range(0, slowest.Length / 2).MaxBy(i => slowest[2 * i]) / 48000.0).ShouldBe(4, 0.015); // 25 %
        (track.Stretch(1.25, cancel: TestContext.Current.CancellationToken).Length / 2.0 / 48000).ShouldBe(1.6, 0.05);
    }

    [Fact]
    public void A_long_file_is_stretched_in_parallel_segments_with_every_beat_in_place()
    {
        // #190: 40 s are four segments of 10 s; a click every second also falls on every join (10 s, 20 s, 30 s).
        const int rate = 48000, seconds = 40;
        var samples = new float[2 * seconds * rate];
        for (var i = 0; i < seconds * rate; i++)
        {
            var value = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / rate));
            if (i % rate < 48)
                value = 0.95f;
            samples[2 * i] = samples[2 * i + 1] = value;
        }
        var track = new BackingTrack(samples, rate);
        var reported = new List<double>();
        var progress = new SynchronousProgress(reported);

        var slow = track.Stretch(0.75, progress, TestContext.Current.CancellationToken);

        (slow.Length / 2.0 / rate).ShouldBe(seconds / 0.75, 0.05);
        for (var beat = 1; beat < seconds; beat++)
        {
            // The click of second `beat` is the loudest sample within 0.3 s of where it belongs at 75 %.
            var expected = (int)(beat / 0.75 * rate);
            var found = Enumerable.Range(expected - rate * 3 / 10, rate * 6 / 10).MaxBy(i => slow[2 * i]);
            ((found - expected) * 1000.0 / rate).ShouldBeInRange(-15, 15, $"beat {beat}");
            slow[2 * found].ShouldBeGreaterThan(0.6f, $"beat {beat} is there");
        }
        reported.ShouldNotBeEmpty();
        reported.Max().ShouldBe(1, 1e-9); // every frame counted once
    }

    // Progress<T> posts to a context; this reports on the calling (worker) thread, as the stretch does.
    private sealed class SynchronousProgress(List<double> reported) : IProgress<double>
    {
        public void Report(double value)
        {
            lock (reported)
                reported.Add(value);
        }
    }

    [Fact]
    public void A_stretched_copy_plays_where_the_song_position_is_at_its_tempo()
    {
        var track = Ramp(100);
        track.OffsetMs = 20; // 20 frames of the file
        var stretched = Enumerable.Range(0, 200).SelectMany(n => new[] { (float)n, (float)-n }).ToArray();
        track.Use(stretched, 0.5);
        track.Factor.ShouldBe(0.5);
        Mix(track, 10, 1).ShouldBe([50f, -50]); // song frame 10 + 20 / 0.5
        track.Preparing = true;
        Mix(track, 10, 1).ShouldBe([0f, 0]); // silent while a copy is made
        track.Use([], 1); // back to 100 %: the file itself
        Mix(track, 10, 1).ShouldBe([30f, -30]);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // MediaFoundation
    public void A_file_is_decoded_to_stereo_at_the_engine_rate()
    {
        // One second of a mono 44.1 kHz WAV, decoded at 48 kHz.
        var path = Path.Combine(_dir, "click.wav");
        using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 1)))
            writer.WriteSamples([.. Enumerable.Range(0, 44100).Select(i => (float)Math.Sin(i * 0.05) * 0.5f)], 0, 44100);
        var track = BackingTrack.Decode(path, 48000);
        track.SampleRate.ShouldBe(48000);
        track.Duration.TotalSeconds.ShouldBe(1, 0.01);
        var samples = track.Samples.ToArray();
        samples[2 * 1000].ShouldBe(samples[2 * 1000 + 1]); // mono on both sides
        samples.Max().ShouldBeGreaterThan(0.4f);
        Should.Throw<InvalidDataException>(() => BackingTrack.Decode(Path.Combine(_dir, "missing.mp3"), 48000));
    }
}
