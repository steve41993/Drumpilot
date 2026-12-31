using Drumpilot.Audio.Stems;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Drumpilot.Audio.Tests;

/// <summary>#68: drum removal (ADR-0008): Spleeter's spectral pipeline, Demucs' segments and shifts, and the stored result.</summary>
public sealed class DrumRemovalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    public DrumRemovalTests() => Directory.CreateDirectory(_dir);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    // Interleaved stereo noise, a different signal on each side.
    private static float[] Noise(int frames, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, 2 * frames).Select(_ => (float)(random.NextDouble() * 0.6 - 0.3))];
    }

    private static double MaxDifference(float[] a, float[] b) => a.Zip(b).Max(p => Math.Abs(p.First - p.Second));

    [Fact]
    public void Spleeter_gives_the_mix_back_without_drums_and_nothing_back_with_only_drums()
    {
        var input = Noise(30_000); // more than one 512-frame block at hop 1024
        var progress = new List<double>();

        // No drums found: the drumless version is the mix (STFT, overlap-add and the band above 1024 bins are exact).
        using var none = new SpleeterSeparator((stem, x) => stem == "drums" ? new float[x.Length] : [.. x]);
        var kept = none.RemoveDrums(input, new Progress(progress), Ct);
        kept.Length.ShouldBe(input.Length);
        MaxDifference(kept, input).ShouldBeLessThan(1e-4);
        progress.ShouldNotBeEmpty();
        progress[^1].ShouldBe(1, 1e-9);

        // Everything is drums: nothing is left.
        using var all = new SpleeterSeparator((stem, x) => stem == "drums" ? [.. x] : new float[x.Length]);
        all.RemoveDrums(input, cancel: Ct).Max(Math.Abs).ShouldBeLessThan(1e-4f);

        // Half the energy: a mask of ½ halves every bin, the band above 11 kHz as well (the frame's mean).
        using var half = new SpleeterSeparator((stem, x) => stem is "drums" or "bass" ? [.. x] : new float[x.Length]);
        MaxDifference(half.RemoveDrums(input, cancel: Ct), [.. input.Select(v => v / 2)]).ShouldBeLessThan(1e-4);
        none.Key.ShouldBe("spleeter");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Demucs_segments_fade_into_each_other_without_seams(bool high)
    {
        // A model that hears half of every sample as drums: the drumless version is exactly half the mix, also where segments
        // overlap, at the end of a shorter last segment and, with the high quality, over both shifts.
        var input = Noise(DemucsSeparator.Segment * 2 + 12_345);
        var calls = 0;
        using var separator = new DemucsSeparator(segment =>
        {
            calls++;
            return [.. segment.Select(v => v / 2)];
        }, high);
        var progress = new List<double>();
        var drumless = separator.RemoveDrums(input, new Progress(progress), Ct);
        MaxDifference(drumless, [.. input.Select(v => v / 2)]).ShouldBeLessThan(1e-5);
        separator.Key.ShouldBe(high ? "demucs-hq" : "demucs");
        calls.ShouldBe(high ? 2 * 4 : 3); // 2.04 segments long: at 50 % overlap 4 segments, twice; at 25 % 3
        progress[^1].ShouldBe(1);
    }

    [Fact]
    public void Demucs_cancels_between_segments()
    {
        using var cancel = new CancellationTokenSource();
        using var separator = new DemucsSeparator(segment =>
        {
            cancel.Cancel();
            return new float[segment.Length];
        }, high: false);
        Should.Throw<OperationCanceledException>(() => separator.RemoveDrums(Noise(DemucsSeparator.Segment * 2), cancel: cancel.Token));
    }

    // #237: PRIVACY.md says that Drumpilot turns the trace events of ONNX Runtime off; OnnxModel does, so nothing may go round it.
    [Fact]
    public void Only_OnnxModel_opens_and_runs_models()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Drumpilot.slnx")))
            root = root.Parent;
        string[] projects = [.. Directory.EnumerateDirectories(Path.Combine(root.FullName, "src"))];
        projects.SelectMany(p => Directory.EnumerateDirectories(p).Where(d => Path.GetFileName(d) is not ("bin" or "obj"))
                .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)).Concat(Directory.EnumerateFiles(p, "*.cs")))
            .Where(f => File.ReadAllText(f) is var code && (code.Contains("InferenceSession", StringComparison.Ordinal) || code.Contains("OrtEnv", StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ShouldBe(["OnnxModel.cs"]);
    }

    [Fact]
    public void A_file_that_is_no_htdemucs_model_is_refused()
    {
        var path = Path.Combine(_dir, "nothing.onnx");
        File.WriteAllBytes(path, [1, 2, 3]);
        Should.Throw<InvalidDataException>(() => new DemucsSeparator(path, high: false));
        // The bundled Spleeter networks load, but they are no HTDemucs.
        Should.Throw<InvalidDataException>(() => new DemucsSeparator(Path.Combine(DrumModels.BundledSpleeterDirectory, "drums.fp16.onnx"), high: false));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // MediaFoundation
    public void The_drumless_version_is_stored_next_to_the_recording_and_the_best_one_wins()
    {
        Drumless.FileFor("media/backing/ab12.mp3", "demucs").ShouldBe("media/backing/ab12.nodrums.demucs.wav");
        Drumless.FileFor(@"C:\data\media\backing\ab12.mp3", "spleeter").ShouldBe(@"C:\data\media\backing\ab12.nodrums.spleeter.wav");

        var backing = Path.Combine(_dir, "song.wav");
        var input = Noise(44_100); // one second
        Drumless.Write(backing, input, IDrumSeparator.SampleRate);
        Drumless.Best(backing).ShouldBeNull();

        using (var spleeter = new SpleeterSeparator((stem, x) => stem is "drums" or "bass" ? [.. x] : new float[x.Length]))
            Drumless.Create(backing, spleeter, cancel: Ct).ShouldBe(Drumless.FileFor(backing, "spleeter"));
        Drumless.Best(backing).ShouldBe((Drumless.FileFor(backing, "spleeter"), "spleeter"));
        var stored = BackingTrack.Decode(Drumless.FileFor(backing, "spleeter"), IDrumSeparator.SampleRate).Samples.ToArray();
        stored.Length.ShouldBe(input.Length); // sample-aligned with the recording
        MaxDifference(stored, [.. input.Select(v => v / 2)]).ShouldBeLessThan(1e-3); // 16-bit

        using (var demucs = new DemucsSeparator(segment => new float[segment.Length], high: false))
            Drumless.Create(backing, demucs, cancel: Ct);
        Drumless.Best(backing)!.Value.Model.ShouldBe("demucs");
        File.Exists(Drumless.FileFor(backing, "spleeter")).ShouldBeFalse(); // the weaker version is replaced

        Drumless.DeleteAll(backing);
        Drumless.All(backing).ShouldBeEmpty();
    }

    // Twenty seconds of "band" (noise bursts and tones at irregular times, so the music is unambiguous) at 44.1 kHz, mono on both sides.
    private static float[] Band(int seconds = 20, int seed = 5, double speed = 1)
    {
        const int rate = IDrumSeparator.SampleRate;
        var random = new Random(seed);
        var frames = (int)(seconds * rate / speed);
        var events = Enumerable.Range(0, seconds * 3).Select(_ => (At: random.NextDouble() * seconds, Pitch: 200 + random.Next(600))).ToList();
        var stereo = new float[2 * frames];
        for (var i = 0; i < frames; i++)
        {
            var t = i * speed / rate;
            double value = 0;
            foreach (var (at, pitch) in events)
                if (t >= at && t < at + 0.3)
                    value += 0.2 * Math.Sin(2 * Math.PI * pitch * t) * Math.Exp(-(t - at) * 8);
            stereo[2 * i] = stereo[2 * i + 1] = (float)value;
        }
        return stereo;
    }

    [Fact]
    public void A_drumless_file_from_elsewhere_is_found_in_the_recording_to_the_sample()
    {
        // #169: the drumless file starts 1.234 s into the recording (e.g. another upload without the first second).
        var band = Band();
        const int start = 54_419; // 1.234 s
        var drumless = band.AsSpan(2 * start).ToArray();
        var random = new Random(9);
        var recording = band.Select((v, i) => v + (i / 2 % 22050 < 600 ? (float)(random.NextDouble() - 0.5) : 0)).ToArray(); // plus "drums"
        var found = DrumlessAlignment.Find(recording, drumless, Ct);
        found.OffsetMs.ShouldBe(start * 1000.0 / 44100, 0.05);
        found.Drifts.ShouldBeFalse();
        // The other way round: the drumless file has half a second more in front.
        var padded = new float[2 * 22050].Concat(band).ToArray();
        DrumlessAlignment.Find(recording, padded, Ct).OffsetMs.ShouldBe(-500, 0.05);

        // Aligned, it plays with the recording sample for sample.
        var aligned = DrumlessAlignment.Shift(drumless, recording.Length / 2, found.OffsetMs, 44100);
        aligned.Length.ShouldBe(recording.Length);
        aligned.AsSpan(2 * start, 1000).ToArray().ShouldBe(band.AsSpan(2 * start, 1000).ToArray());
        aligned.AsSpan(0, 2 * start).ToArray().ShouldAllBe(v => v == 0);

        // A short song: the FFT is shorter than the ±60 s searched, which must not wrap around to a far-off lag.
        var shortBand = Band(4, seed: 3);
        DrumlessAlignment.Find(shortBand, shortBand.AsSpan(2 * 4410).ToArray(), Ct).OffsetMs.ShouldBe(100, 0.05);

        // A version 2 % faster drifts away: not the same recording.
        DrumlessAlignment.Find(recording, Band(speed: 1.02), Ct).Drifts.ShouldBeTrue();
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")] // MediaFoundation
    public void An_own_drumless_file_is_kept_aligned_next_to_the_recording_and_wins()
    {
        var backing = Path.Combine(_dir, "song.wav");
        var band = Band(5);
        Drumless.Write(backing, band, 44100);
        var file = Path.Combine(_dir, "From UVR.wav");
        Drumless.Write(file, band.AsSpan(2 * 4410).ToArray(), 44100); // starts 0.1 s in
        Drumless.Own(backing).ShouldBeNull();

        var copy = Drumless.AttachOwn(backing, file);
        copy.ShouldEndWith(".nodrums.own.source.wav");
        Drumless.Own(backing).ShouldBe(new Drumless.OwnFile(copy, "From UVR.wav", null));
        Drumless.Best(backing).ShouldBeNull(); // not aligned yet: it does not play

        Drumless.SaveOwn(backing, 100);
        Drumless.Own(backing)!.OffsetMs.ShouldBe(100);
        Drumless.Best(backing).ShouldBe((Drumless.FileFor(backing, "own"), "own"));
        var stored = BackingTrack.Decode(Drumless.FileFor(backing, "own"), 44100).Samples.ToArray();
        stored.Length.ShouldBe(band.Length);
        MaxDifference(stored.AsSpan(2 * 4410).ToArray(), band.AsSpan(2 * 4410).ToArray()).ShouldBeLessThan(1e-3); // sample-aligned

        using (var demucs = new DemucsSeparator(segment => new float[segment.Length], high: false))
            Drumless.Create(backing, demucs, cancel: Ct);
        Drumless.Best(backing)!.Value.Model.ShouldBe("own"); // the own file ranks first; the model's stays as a fallback
        Drumless.DeleteOwn(backing);
        (Drumless.Own(backing), Drumless.Best(backing)!.Value.Model).ShouldBe((null, "demucs"));
        Drumless.AttachOwn(backing, file);
        Drumless.DeleteAll(backing);
        (Drumless.Own(backing), Drumless.Best(backing)).ShouldBe((null, null));
    }

    [Fact]
    public void The_bundled_Spleeter_takes_noise_bursts_out_of_a_chord()
    {
        // Four seconds: a steady chord (220 + 330 + 440 Hz) and a snare-like noise burst every half second.
        const int rate = IDrumSeparator.SampleRate;
        var random = new Random(7);
        var stereo = new float[2 * 4 * rate];
        var hits = new List<int>();
        for (var i = 0; i < 4 * rate; i++)
        {
            var t = (double)i / rate;
            var value = 0.1 * (Math.Sin(2 * Math.PI * 220 * t) + Math.Sin(2 * Math.PI * 330 * t) + Math.Sin(2 * Math.PI * 440 * t));
            var sinceHit = i % (rate / 2);
            if (sinceHit == 0)
                hits.Add(i);
            value += 0.5 * (random.NextDouble() * 2 - 1) * Math.Exp(-sinceHit / (0.03 * rate));
            stereo[2 * i] = stereo[2 * i + 1] = (float)value;
        }
        using var separator = new SpleeterSeparator(DrumModels.BundledSpleeterDirectory);
        var drumless = separator.RemoveDrums(stereo, cancel: Ct);

        // Energy above 3 kHz (the noise; the chord has none there) in the 40 ms after each hit, before and after.
        double HighEnergy(float[] x, int from)
        {
            double sum = 0;
            for (var i = from + 2; i < from + (int)(0.04 * rate); i++)
            {
                var d = x[2 * i] - x[2 * (i - 1)]; // first difference: a high-pass that leaves the chord far below the noise
                sum += d * d;
            }
            return sum;
        }
        var removed = hits.Skip(1).Average(h => 10 * Math.Log10(HighEnergy(stereo, h) / HighEnergy(drumless, h)));
        removed.ShouldBeGreaterThan(6, "the noise bursts should lose most of their energy");

        // Between the hits (the bursts have died away) the chord stays.
        double Energy(float[] x, int from, int to)
        {
            double sum = 0;
            for (var i = from; i < to; i++)
                sum += x[2 * i] * x[2 * i];
            return sum;
        }
        var kept = hits.Skip(1).Average(h => 10 * Math.Log10(Energy(stereo, h + rate / 4, h + rate / 2 - 100) / Energy(drumless, h + rate / 4, h + rate / 2 - 100)));
        kept.ShouldBeLessThan(3, "the chord should stay");
    }

    private sealed class Progress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
