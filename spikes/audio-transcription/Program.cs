// #67 spike: audio → drum notation. Beat This! finds beats and downbeats (bar 1, tempo, drift); ADTOF transcribes the drums. Both
// are measured on the owner's songs against their tabs, aligned to the recordings (#180): the bar starts and the notes in audio time.
//
// Usage: AudioTranscription <library.db copy> <data folder (media/…)> <models folder (beat-this/, adtof/)> [song title filter]
using System.Diagnostics;
using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Data;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

var (db, data, models) = (args[0], args[1], args[2]);
var filter = args.Length > 3 ? args[3] : null;
var repository = new LibraryRepository(db);
using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
using var beatThis = new InferenceSession(Path.Combine(models, "beat-this", "beat_this.onnx"), options);
using var adtof = new InferenceSession(Path.Combine(models, "adtof", "adtof_frame_rnn.onnx"), options);
var melBank = ReadFloats(Path.Combine(models, "beat-this", "mel-filterbank.bin")); // [513, 128] row-major

foreach (var entry in repository.List().Where(e => e.Backing is not null && (filter is null || e.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))))
{
    var song = repository.Load(entry.Id)!;
    if (entry.Intro is { } intro)
        song = SongIntro.Prepend(song, intro);
    var timeline = new Timeline(song);
    var media = Path.Combine(data, entry.Backing!.File);
    var drumlessFile = Directory.GetFiles(Path.GetDirectoryName(media)!, Path.GetFileNameWithoutExtension(media) + ".nodrums.*.wav").FirstOrDefault();
    Console.WriteLine($"\n=== {entry.Title} ({timeline.Measures.Count} bars, {song.InitialTempoBpm:0} BPM){(drumlessFile is null ? "" : ", drumless version: " + Path.GetFileName(drumlessFile))}");

    // Ground truth: the tab aligned to the recording, with the owner's pins if there are any, else Auto-align's (#180).
    var at44 = BackingTrack.Decode(media, 44100, drumlessFile);
    var anchors = entry.Backing.Anchors.Count >= 2 ? entry.Backing.Anchors
        : AlignmentAnalysis.Suggest(timeline, song, at44.Drums(), 44100).Pins;
    var alignment = BackingAlignment.Of(timeline, anchors, entry.Backing.OffsetMs, entry.Backing.Speed);
    double AudioSeconds(long tick) => alignment.AudioMsAt(tick, timeline.TempoMap) / 1000;
    var duration = at44.Duration.TotalSeconds;
    var barStarts = timeline.Measures.Select(m => AudioSeconds(m.StartTick)).Where(t => t >= 0 && t < duration).ToList();
    Console.WriteLine($"truth: {(entry.Backing.Anchors.Count >= 2 ? "owner's" : "Auto-align's")} {anchors.Count} pins; bar 1 at {barStarts.FirstOrDefault():0.000} s; {barStarts.Count} bars in the recording");

    // --- Beat This! on the full mix -------------------------------------------------------------------------------------
    var watch = Stopwatch.StartNew();
    var mono22 = Mono(BackingTrack.Decode(media, 22050).Samples);
    var spect = LogMel(mono22, melBank);
    var (beatLogits, downLogits) = RunBeatThis(beatThis, spect);
    var beats = Peaks(beatLogits).Select(f => f / 50.0).ToList();
    var downbeats = Peaks(downLogits).Select(f => f / 50.0).Select(d => beats.Count == 0 ? d : beats.MinBy(b => Math.Abs(b - d))).Distinct().ToList();
    Console.WriteLine($"Beat This!: {beats.Count} beats, {downbeats.Count} downbeats in {watch.Elapsed.TotalSeconds:0.0} s ({duration:0} s of audio)");
    // Only where the tab is (a recording may go on before and after it).
    var (tabFrom, tabTo) = (barStarts[0] - 0.5, AudioSeconds(timeline.TotalTicks) + 0.5);
    Report("downbeats vs bar starts", barStarts, [.. downbeats.Where(d => d >= tabFrom && d <= tabTo)], 0.07);
    var firstDrumBar = timeline.Measures.First(m => song.Measures[m.WrittenIndex].Notes.Count > 0);
    var bar1 = AudioSeconds(firstDrumBar.StartTick);
    var nearest = downbeats.Count == 0 ? double.NaN : downbeats.MinBy(d => Math.Abs(d - bar1));
    Console.WriteLine($"  first drum bar ({firstDrumBar.PlayedIndex + 1}) at {bar1:0.000} s; nearest downbeat {nearest:0.000} s ({1000 * (nearest - bar1):+0;-0} ms); first downbeat {downbeats.FirstOrDefault():0.000} s");
    // Tempo per 8 bars: from the beats vs. the tab's aligned bars (where the recording drifts, both should move).
    var tempi = new List<string>();
    for (var b = 0; b + 8 < barStarts.Count; b += 16)
    {
        var (t0, t1) = (barStarts[b], barStarts[b + 8]);
        var inside = beats.Where(x => x >= t0 && x < t1).ToList();
        if (inside.Count < 4)
            continue;
        var gaps = inside.Zip(inside.Skip(1), (x, y) => y - x).Order().ToList();
        var trackerBpm = 60 / gaps[gaps.Count / 2]; // the median spacing: a missed beat does not slow it down
        var tabBpm = 60 * 8 * song.Measures[timeline.Measures[b].WrittenIndex].TimeSignature.Numerator / (t1 - t0);
        tempi.Add($"bar {b + 1}: {trackerBpm:0.0}/{tabBpm:0.0}");
    }
    Console.WriteLine("  tempo tracker/tab: " + string.Join(", ", tempi));

    // --- ADTOF: full mix, and the drums alone when there is a drumless version -----------------------------------------
    var truthHits = TruthHits(timeline, song, AudioSeconds, duration);
    var tabSpan = (barStarts[0] - 0.5, AudioSeconds(timeline.TotalTicks) + 0.5);
    foreach (var (name, signal) in new[] { ("full mix", Mono(at44.Samples)), ("drums stem", drumlessFile is null ? null : Mono(at44.Drums())) })
    {
        if (signal is null)
            continue;
        watch.Restart();
        var activations = RunAdtof(adtof, signal);
        var detected = AdtofHits(activations).Select(h => h.Where(t => t >= tabSpan.Item1 && t <= tabSpan.Item2).ToList()).ToArray();
        Console.WriteLine($"ADTOF on the {name}: {watch.Elapsed.TotalSeconds:0.0} s");
        for (var c = 0; c < Classes.Length; c++)
            Report($"  {Classes[c],-8}", truthHits[c], detected[c], 0.05);
        if (name != "drums stem")
            continue;
        // The model-free fallback: onsets in three bands of the drums stem (kick, snare, hi-hat), no other classes.
        var bands = BandOnsets(signal);
        Console.WriteLine("Band onsets on the drums stem (fallback):");
        foreach (var (c, band) in new[] { (0, 0), (1, 1), (3, 2) })
            Report($"  {Classes[c],-8}", truthHits[c], [.. bands[band].Where(t => t >= tabSpan.Item1 && t <= tabSpan.Item2)], 0.05);
    }
}

// The tab's notes in audio time per ADTOF class (bass drum, snare, toms, hi-hat, cymbals + ride).
static List<double>[] TruthHits(Timeline timeline, Song song, Func<long, double> seconds, double duration)
{
    var hits = Enumerable.Range(0, Classes.Length).Select(_ => new List<double>()).ToArray();
    foreach (var note in timeline.Notes())
    {
        var c = ClassOf(note.Note.Instrument);
        var t = seconds(note.Tick);
        if (c >= 0 && t >= 0 && t < duration)
            hits[c].Add(t);
    }
    return [.. hits.Select(h => h.Distinct().Order().ToList())];
}

static int ClassOf(DrumInstrument instrument) => instrument switch
{
    DrumInstrument.Kick or DrumInstrument.Kick2 => 0,
    DrumInstrument.Snare => 1,
    DrumInstrument.Tom1 or DrumInstrument.Tom2 or DrumInstrument.Tom3 or DrumInstrument.Tom4 or DrumInstrument.FloorTom => 2,
    DrumInstrument.HiHat or DrumInstrument.HiHatPedal => 3,
    DrumInstrument.Crash1 or DrumInstrument.Crash2 or DrumInstrument.China or DrumInstrument.Splash or DrumInstrument.Ride => 4,
    _ => -1,
};

// Precision, recall and F-measure with one-to-one matching within the tolerance (both lists sorted).
static void Report(string name, List<double> truth, List<double> detected, double tolerance)
{
    var used = new bool[detected.Count];
    var matched = 0;
    var errors = new List<double>();
    var j = 0;
    foreach (var t in truth)
    {
        while (j < detected.Count && detected[j] < t - tolerance)
            j++;
        for (var k = j; k < detected.Count && detected[k] <= t + tolerance; k++)
            if (!used[k])
            {
                used[k] = true;
                matched++;
                errors.Add(detected[k] - t);
                break;
            }
    }
    var p = detected.Count == 0 ? 0 : (double)matched / detected.Count;
    var r = truth.Count == 0 ? 0 : (double)matched / truth.Count;
    var f = p + r == 0 ? 0 : 2 * p * r / (p + r);
    var offset = errors.Count == 0 ? 0 : 1000 * errors.Average();
    Console.WriteLine($"  {name}: F {f:0.00}  (P {p:0.00}, R {r:0.00}; {truth.Count} in the tab, {detected.Count} found; mean offset {offset:+0;-0} ms)");
}

static float[] ReadFloats(string path)
{
    var bytes = File.ReadAllBytes(path);
    var floats = new float[bytes.Length / 4];
    Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
    return floats;
}

// The arithmetic mean of both channels (Beat This!'s contract; ADTOF expects mono too).
static float[] Mono(ReadOnlySpan<float> stereo)
{
    var mono = new float[stereo.Length / 2];
    for (var i = 0; i < mono.Length; i++)
        mono[i] = 0.5f * (stereo[2 * i] + stereo[2 * i + 1]);
    return mono;
}

// Beat This!'s features: STFT (n_fft 1024, hop 441, periodic Hann, centred with reflect padding), magnitude / sqrt(1024), the
// mel filterbank, log1p(1000 · x). [frames, 128].
static float[][] LogMel(float[] x, float[] bank)
{
    const int n = 1024, hop = 441, bins = 513, mels = 128;
    var window = Enumerable.Range(0, n).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)).ToArray();
    var frames = 1 + x.Length / hop;
    var result = new float[frames][];
    var re = new double[n];
    var im = new double[n];
    float Sample(int i) => x[i < 0 ? -i : i >= x.Length ? 2 * (x.Length - 1) - i : i]; // reflect
    for (var f = 0; f < frames; f++)
    {
        var start = f * hop - n / 2;
        for (var i = 0; i < n; i++)
            (re[i], im[i]) = (Sample(start + i) * window[i], 0);
        Fft(re, im);
        var mel = new float[mels];
        for (var k = 0; k < bins; k++)
        {
            var mag = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) / Math.Sqrt(n);
            for (var m = 0; m < mels; m++)
                mel[m] += (float)(mag * bank[k * mels + m]);
        }
        for (var m = 0; m < mels; m++)
            mel[m] = (float)Math.Log(1 + 1000 * mel[m]);
        result[f] = mel;
    }
    return result;
}


// Beat This! in windows of 1500 frames with 6-frame borders, the first window keeping overlapping frames (split_piece /
// aggregate_prediction, keep_first); the last window is shifted to end with the piece.
static (float[] Beat, float[] Down) RunBeatThis(InferenceSession session, float[][] spect)
{
    const int chunk = 1500, border = 6;
    var total = spect.Length;
    var starts = new List<int>();
    for (var s = -border; s < total - border; s += chunk - 2 * border)
        starts.Add(s);
    if (starts.Count > 1 && total - starts[^1] < chunk)
        starts[^1] = Math.Max(-border, total - chunk + border);
    var (beat, down) = (new float[total], new float[total]);
    var filled = new bool[total];
    foreach (var s in starts)
    {
        var input = new DenseTensor<float>([1, chunk, 128]);
        for (var f = 0; f < chunk; f++)
            if (s + f >= 0 && s + f < total)
                for (var m = 0; m < 128; m++)
                    input[0, f, m] = spect[s + f][m];
        using var results = session.Run([NamedOnnxValue.CreateFromTensor("spect", input)]);
        var b = results.First(r => r.Name == "beat").AsTensor<float>();
        var d = results.First(r => r.Name == "downbeat").AsTensor<float>();
        for (var f = border; f < chunk - border; f++)
        {
            var at = s + f;
            if (at < 0 || at >= total || filled[at])
                continue;
            (beat[at], down[at], filled[at]) = (b[0, f], d[0, f], true);
        }
    }
    return (beat, down);
}

// Beat This!'s minimal postprocessing: logits above 0 that are the maximum of 7 frames; neighbours within a frame merged.
static List<int> Peaks(float[] logits)
{
    var peaks = new List<int>();
    for (var f = 0; f < logits.Length; f++)
    {
        if (logits[f] <= 0)
            continue;
        var max = true;
        for (var k = Math.Max(0, f - 3); k <= Math.Min(logits.Length - 1, f + 3) && max; k++)
            max = logits[k] <= logits[f];
        if (max && (peaks.Count == 0 || f - peaks[^1] > 1))
            peaks.Add(f);
    }
    return peaks;
}

static float[,] RunAdtof(InferenceSession session, float[] mono)
{
    var input = new DenseTensor<float>(mono, [1, mono.Length]);
    using var results = session.Run([NamedOnnxValue.CreateFromTensor("waveform", input)]);
    var output = results.First().AsTensor<float>();
    var frames = output.Dimensions[1];
    var activations = new float[frames, 5];
    for (var f = 0; f < frames; f++)
        for (var c = 0; c < 5; c++)
            activations[f, c] = output[0, f, c];
    return activations;
}

// The authors' peak picking per class (madmom NotePeakPickingProcessor at 100 fps: pre_avg 0.1 s, post_avg 0.01 s, pre_max 0.02 s,
// post_max 0.01 s, combine 0.02 s) with their thresholds.
static List<double>[] AdtofHits(float[,] activations)
{
    float[] thresholds = [0.22f, 0.24f, 0.32f, 0.22f, 0.30f];
    var frames = activations.GetLength(0);
    var hits = new List<double>[5];
    for (var c = 0; c < 5; c++)
    {
        hits[c] = [];
        for (var f = 0; f < frames; f++)
        {
            var a = activations[f, c];
            if (a < thresholds[c])
                continue;
            var max = true;
            for (var k = Math.Max(0, f - 2); k <= Math.Min(frames - 1, f + 1) && max; k++)
                max = activations[k, c] <= a;
            if (!max)
                continue;
            double sum = 0;
            var (from, to) = (Math.Max(0, f - 10), Math.Min(frames - 1, f + 1));
            for (var k = from; k <= to; k++)
                sum += activations[k, c];
            if (a < sum / (to - from + 1))
                continue;
            var t = f / 100.0;
            if (hits[c].Count == 0 || t - hits[c][^1] > 0.02)
                hits[c].Add(t);
        }
    }
    return hits;
}

partial class Program
{
    static readonly string[] Classes = ["kick", "snare", "toms", "hi-hat", "cymbals"];
    // In-place radix-2 FFT.
    internal static void Fft(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
                ((re[i], re[j]), (im[i], im[j])) = ((re[j], re[i]), (im[j], im[i]));
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            for (var i = 0; i < n; i += len)
                for (var k = 0; k < len / 2; k++)
                {
                    var (wr, wi) = (Math.Cos(angle * k), Math.Sin(angle * k));
                    var (ur, ui) = (re[i + k], im[i + k]);
                    var (vr, vi) = (re[i + k + len / 2] * wr - im[i + k + len / 2] * wi, re[i + k + len / 2] * wi + im[i + k + len / 2] * wr);
                    (re[i + k], im[i + k]) = (ur + vr, ui + vi);
                    (re[i + k + len / 2], im[i + k + len / 2]) = (ur - vr, ui - vi);
                }
        }
    }
}

partial class Program
{
    // The fallback without a model: per 10 ms frame the energy in three bands of the drums stem (kick 30–150 Hz, snare 150–2500 Hz
    // with its body and crack, hi-hat 6–16 kHz), its rise in dB, and peaks above an adaptive threshold (the median of ±1 s plus
    // a margin). A snare also rings in the kick band and a crash in all of them, so this is a floor, not a transcriber.
    static List<double>[] BandOnsets(float[] mono)
    {
        const int rate = 44100, n = 2048, hop = 441;
        (double From, double To)[] ranges = [(30, 150), (150, 2500), (6000, 16000)];
        var window = Enumerable.Range(0, n).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)).ToArray();
        var frames = mono.Length / hop;
        var rise = new double[3][];
        for (var b = 0; b < 3; b++)
            rise[b] = new double[frames];
        var previous = new double[3];
        var (re, im) = (new double[n], new double[n]);
        for (var f = 0; f < frames; f++)
        {
            var start = f * hop - n / 2;
            for (var i = 0; i < n; i++)
                (re[i], im[i]) = (start + i >= 0 && start + i < mono.Length ? mono[start + i] * window[i] : 0, 0);
            Fft(re, im);
            for (var b = 0; b < 3; b++)
            {
                var (k0, k1) = ((int)(ranges[b].From * n / rate), (int)(ranges[b].To * n / rate));
                double energy = 0;
                for (var k = k0; k <= k1; k++)
                    energy += re[k] * re[k] + im[k] * im[k];
                var db = 10 * Math.Log10(energy + 1e-9);
                rise[b][f] = Math.Max(0, db - previous[b]);
                previous[b] = db;
            }
        }
        var hits = new List<double>[3];
        for (var b = 0; b < 3; b++)
        {
            hits[b] = [];
            var r = rise[b];
            for (var f = 1; f < frames - 1; f++)
            {
                if (r[f] < r[f - 1] || r[f] < r[f + 1])
                    continue;
                var around = r.Skip(Math.Max(0, f - 100)).Take(200).Order().ToList();
                var threshold = around[around.Count / 2] + 6; // dB above the usual rise
                if (r[f] < threshold)
                    continue;
                var t = f / 100.0;
                if (hits[b].Count == 0 || t - hits[b][^1] > 0.04)
                    hits[b].Add(t);
            }
        }
        return hits;
    }
}
