// Spike #137: remove the drums of a song with Spleeter 4stems and with HTDemucs (ONNX Runtime; --demucs: any HTDemucs file with
// overlap, shifts and the htdemucs_ft drums specialist), time them and measure how much
// of the drums is left. Usage: StemSeparation <models dir> <out dir> <audio file>...
// <models dir>/spleeter/{drums,bass,other,vocals}.fp16.onnx, <models dir>/demucs/htdemucs_fp16weights.onnx
using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

const int Rate = 44100;
if (args[0] == "--mp3")
{
    // StemSeparation --mp3 <wav dir> <mp3 dir>: the results as 192 kbit/s MP3 for listening (Windows' Media Foundation encoder).
    Directory.CreateDirectory(args[2]);
    NAudio.MediaFoundation.MediaFoundationApi.Startup();
    foreach (var wav in Directory.GetFiles(args[1], "*.wav"))
    {
        using var reader = new WaveFileReader(wav);
        var pcm = new SampleToWaveProvider16(reader.ToSampleProvider());
        var mp3 = Path.Combine(args[2], Path.GetFileNameWithoutExtension(wav) + ".mp3");
        MediaFoundationEncoder.EncodeToMp3(pcm, mp3, 192_000);
        Console.WriteLine(mp3);
    }
    return;
}
if (args[0] == "--demucs")
{
    // StemSeparation --demucs <model.onnx> <tag> <overlap 0–0.9> <shifts> <specialist 0|1> <wav dir> <audio file>...
    // A specialist (htdemucs_ft drums) has only its drums row right: drumless = the mix less the drums.
    var (model, tag, overlapShare, shifts, specialist, wavDir) =
        (args[1], args[2], double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture), int.Parse(args[4]), args[5] == "1", args[6]);
    Directory.CreateDirectory(wavDir);
    var t = Stopwatch.StartNew();
    using var session = new InferenceSession(model, new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL });
    Console.WriteLine($"{tag}: loaded in {t.Elapsed.TotalSeconds:0.0} s (overlap {overlapShare:P0}, {shifts} shift(s), specialist {specialist})");
    foreach (var file in args.Skip(7))
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var (l, r) = Decode(file);
        var seconds = l.Length / (double)Rate;
        t.Restart();
        var (drums, others) = Demucs.Separate(session, l, r, overlapShare, shifts, specialist);
        var time = t.Elapsed.TotalSeconds;
        Console.WriteLine($"  {name}: {seconds:0.0} s song in {time:0.0} s ({seconds / time:0.00}× real time)");
        Write(Path.Combine(wavDir, $"{name}.{tag}.nodrums.wav"), others);
        Write(Path.Combine(wavDir, $"{name}.{tag}.drums.wav"), drums);
        var mix = Mono(l, r);
        var reference = Mono(drums.Left, drums.Right);
        var rest = Mono(others.Left, others.Right);
        foreach (var (band, lo, hi) in new[] { ("kick", 40.0, 120.0), ("snare", 150.0, 400.0), ("cymbals", 6000.0, 16000.0) })
        {
            var drumsBand = Bleed.BandEnergy(reference, lo, hi);
            var m = Bleed.BandEnergy(mix, lo, hi);
            var o = Bleed.BandEnergy(rest, lo, hi);
            Console.WriteLine($"    {band,-8} removed at drum hits {Bleed.Db(m, o, Bleed.Loudest(drumsBand, 0.10)),5:0.0} dB, elsewhere {Bleed.Db(m, o, Bleed.Quietest(drumsBand, 0.50)),4:0.0} dB");
        }
    }
    return;
}
var models = args[0];
var outDir = args[1];
Directory.CreateDirectory(outDir);
Console.WriteLine($"CPU: {Environment.ProcessorCount} logical cores, ORT {OrtEnv.Instance().GetVersionString()}");

var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
var load = Stopwatch.StartNew();
var spleeter = new[] { "drums", "bass", "other", "vocals" }
    .ToDictionary(s => s, s => new InferenceSession(Path.Combine(models, "spleeter", s + ".fp16.onnx"), options));
Console.WriteLine($"Spleeter loaded in {load.Elapsed.TotalSeconds:0.0} s");
load.Restart();
using var demucs = new InferenceSession(Path.Combine(models, "demucs", "htdemucs_fp16weights.onnx"), options);
Console.WriteLine($"HTDemucs loaded in {load.Elapsed.TotalSeconds:0.0} s");
foreach (var (name, meta) in spleeter["drums"].ModelMetadata.CustomMetadataMap)
    Console.WriteLine($"  spleeter meta {name} = {meta}");

foreach (var file in args.Skip(2))
{
    var name = Path.GetFileNameWithoutExtension(file);
    var (left, right) = Decode(file);
    var seconds = left.Length / (double)Rate;
    Console.WriteLine($"\n{name}: {seconds:0.0} s");

    var clock = Stopwatch.StartNew();
    var (sDrums, sRest) = Spleeter.Separate(spleeter, left, right);
    var spleeterTime = clock.Elapsed.TotalSeconds;
    Console.WriteLine($"  Spleeter: {spleeterTime:0.0} s ({seconds / spleeterTime:0.0}× real time)");

    clock.Restart();
    var (dDrums, dRest) = Demucs.Separate(demucs, left, right);
    var demucsTime = clock.Elapsed.TotalSeconds;
    Console.WriteLine($"  HTDemucs: {demucsTime:0.0} s ({seconds / demucsTime:0.0}× real time)");

    Write(Path.Combine(outDir, name + ".spleeter.nodrums.wav"), sRest);
    Write(Path.Combine(outDir, name + ".spleeter.drums.wav"), sDrums);
    Write(Path.Combine(outDir, name + ".demucs.nodrums.wav"), dRest);
    Write(Path.Combine(outDir, name + ".demucs.drums.wav"), dDrums);

    // How much of the drums is left: the HTDemucs drums mark where the drums play (per band); the energy removed there by each
    // model, and the energy removed where the drums are quiet (what else was taken away).
    var mix = Mono(left, right);
    var reference = Mono(dDrums.Left, dDrums.Right);
    foreach (var (band, lo, hi) in new[] { ("kick 40–120 Hz", 40.0, 120.0), ("snare 150–400 Hz", 150.0, 400.0), ("cymbals 6–16 kHz", 6000.0, 16000.0) })
    {
        var drumsBand = Bleed.BandEnergy(reference, lo, hi);
        var hits = Bleed.Loudest(drumsBand, 0.10);
        var quiet = Bleed.Quietest(drumsBand, 0.50);
        var m = Bleed.BandEnergy(mix, lo, hi);
        var s = Bleed.BandEnergy(Mono(sRest.Left, sRest.Right), lo, hi);
        var d = Bleed.BandEnergy(Mono(dRest.Left, dRest.Right), lo, hi);
        Console.WriteLine($"  {band,-18} removed at drum hits: Spleeter {Bleed.Db(m, s, hits),5:0.0} dB, HTDemucs {Bleed.Db(m, d, hits),5:0.0} dB"
            + $" | removed elsewhere: Spleeter {Bleed.Db(m, s, quiet),4:0.0} dB, HTDemucs {Bleed.Db(m, d, quiet),4:0.0} dB");
    }
}

static (float[] Left, float[] Right) Decode(string path)
{
    using var reader = new MediaFoundationReader(path);
    ISampleProvider provider = reader.ToSampleProvider();
    if (provider.WaveFormat.SampleRate != Rate)
        provider = new WdlResamplingSampleProvider(provider, Rate);
    var channels = provider.WaveFormat.Channels;
    var (l, r) = (new List<float>(), new List<float>());
    var buffer = new float[4096 * channels];
    int read;
    while ((read = provider.Read(buffer.AsSpan())) > 0)
        for (var i = 0; i + channels <= read; i += channels)
        {
            l.Add(buffer[i]);
            r.Add(channels > 1 ? buffer[i + 1] : buffer[i]);
        }
    return ([.. l], [.. r]);
}

static float[] Mono(float[] l, float[] r)
{
    var m = new float[l.Length];
    for (var i = 0; i < m.Length; i++)
        m[i] = 0.5f * (l[i] + r[i]);
    return m;
}

static void Write(string path, Stereo s)
{
    using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2));
    var buf = new float[s.Left.Length * 2];
    for (var i = 0; i < s.Left.Length; i++)
        (buf[2 * i], buf[2 * i + 1]) = (s.Left[i], s.Right[i]);
    w.WriteSamples(buf, 0, buf.Length);
}

public sealed record Stereo(float[] Left, float[] Right);

/// <summary>HTDemucs (StemSplitio export): raw stereo 44.1 kHz in 7.8 s segments, 25 % overlap with linear fades, stems drums/bass/other/vocals.</summary>
public static class Demucs
{
    private const int N = 343980;

    /// <summary>
    /// <paramref name="overlapShare"/>: the share of a segment that overlaps the next (0.25 as in Demucs), with linear fades.
    /// <paramref name="shifts"/>: the song is separated this many times, each started up to 0.5 s later, and averaged (Demucs
    /// "shifts"). A <paramref name="specialist"/> model is right only for its drums row: the rest is the mix less the drums.
    /// </summary>
    public static (Stereo Drums, Stereo Others) Separate(InferenceSession session, float[] left, float[] right, double overlapShare = 0.25,
        int shifts = 1, bool specialist = false)
    {
        var total = left.Length;
        var sum = new float[4, 2, total];
        for (var shift = 0; shift < shifts; shift++)
        {
            var offset = shifts == 1 ? 0 : (int)(shift * 22050L / shifts) + 1; // 0 … 0.5 s, the same each run
            if (shifts == 1)
                offset = 0;
            var (l, r) = (new float[total + offset], new float[total + offset]);
            Array.Copy(left, 0, l, offset, total);
            Array.Copy(right, 0, r, offset, total);
            var stems = Pass(session, l, r, overlapShare);
            for (var s = 0; s < 4; s++)
                for (var c = 0; c < 2; c++)
                    for (var i = 0; i < total; i++)
                        sum[s, c, i] += stems[s, c, i + offset] / shifts;
        }
        var drums = new Stereo(new float[total], new float[total]);
        var rest = new Stereo(new float[total], new float[total]);
        for (var i = 0; i < total; i++)
        {
            drums.Left[i] = sum[0, 0, i];
            drums.Right[i] = sum[0, 1, i];
            rest.Left[i] = specialist ? left[i] - sum[0, 0, i] : sum[1, 0, i] + sum[2, 0, i] + sum[3, 0, i];
            rest.Right[i] = specialist ? right[i] - sum[0, 1, i] : sum[1, 1, i] + sum[2, 1, i] + sum[3, 1, i];
        }
        return (drums, rest);
    }

    private static float[,,] Pass(InferenceSession session, float[] left, float[] right, double overlapShare)
    {
        var total = left.Length;
        var overlap = (int)(N * overlapShare);
        var stride = N - overlap;
        var w = new float[N];
        for (var i = 0; i < N; i++)
            w[i] = 1;
        for (var i = 0; i < overlap; i++)
        {
            var f = overlap == 1 ? 1 : i / (float)(overlap - 1);
            w[i] = Math.Min(w[i], f);
            w[N - 1 - i] = Math.Min(w[N - 1 - i], f);
        }
        var stems = new float[4, 2, total];
        var weight = new float[total];
        var input = new DenseTensor<float>([1, 2, N]);
        for (var start = 0; start < total; start += stride)
        {
            var len = Math.Min(N, total - start);
            input.Buffer.Span.Clear();
            for (var i = 0; i < len; i++)
            {
                input[0, 0, i] = left[start + i];
                input[0, 1, i] = right[start + i];
            }
            using var results = session.Run([NamedOnnxValue.CreateFromTensor("mix", input)]);
            var y = results[0].AsTensor<float>(); // (1, 4, 2, N)
            for (var s = 0; s < 4; s++)
                for (var c = 0; c < 2; c++)
                    for (var i = 0; i < len; i++)
                        stems[s, c, start + i] += y[0, s, c, i] * w[i];
            for (var i = 0; i < len; i++)
                weight[start + i] += w[i];
            if (start + N >= total)
                break;
        }
        for (var i = 0; i < total; i++)
        {
            var k = 1 / Math.Max(weight[i], 1e-8f);
            for (var s = 0; s < 4; s++)
                for (var c = 0; c < 2; c++)
                    stems[s, c, i] *= k;
        }
        return stems;
    }
}

/// <summary>
/// Spleeter 4stems (Best-Practice export): STFT 4096 / hop 1024, periodic Hann, 3072 zeros in front; the networks estimate the
/// magnitudes of the first 1024 bins in blocks of 512 frames; Wiener-like masks (squares over their sum), extended above 1024 bins
/// with each frame's mean; inverse with weighted overlap-add.
/// </summary>
public static class Spleeter
{
    private const int NFft = 4096, Hop = 1024, Pad = NFft - Hop, Bins = 1024, Block = 512, Half = NFft / 2 + 1;

    public static (Stereo Drums, Stereo Others) Separate(Dictionary<string, InferenceSession> sessions, float[] left, float[] right)
    {
        var length = left.Length;
        var frames = (Pad + length + Hop - 1) / Hop;
        var splits = (frames + Block - 1) / Block;
        var window = new float[NFft];
        for (var i = 0; i < NFft; i++)
            window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / NFft));
        var channels = new[] { left, right };

        // Magnitudes of the first 1024 bins, as the networks take them: [2, splits, 512, 1024].
        var input = new DenseTensor<float>([2, splits, Block, Bins]);
        var re = new double[NFft];
        var im = new double[NFft];
        for (var c = 0; c < 2; c++)
            for (var f = 0; f < frames; f++)
            {
                Frame(channels[c], f, window, re, im);
                Fft.Transform(re, im, false);
                for (var k = 0; k < Bins; k++)
                    input[c, f / Block, f % Block, k] = (float)Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
            }

        var estimates = new Dictionary<string, Tensor<float>>();
        var held = new List<IDisposable>();
        foreach (var (stem, session) in sessions)
        {
            var results = session.Run([NamedOnnxValue.CreateFromTensor("x", input)]);
            held.Add(results);
            estimates[stem] = results[0].AsTensor<float>();
        }

        var drums = new Stereo(new float[length], new float[length]);
        var rest = new Stereo(new float[length], new float[length]);
        var outLength = frames * Hop + NFft;
        var drumsOut = new double[outLength];
        var restOut = new double[outLength];
        var wsum = new double[outLength];
        var mask = new double[Half];
        var dRe = new double[NFft];
        var dIm = new double[NFft];
        for (var c = 0; c < 2; c++)
        {
            Array.Clear(drumsOut);
            Array.Clear(restOut);
            Array.Clear(wsum);
            for (var f = 0; f < frames; f++)
            {
                double mean = 0;
                for (var k = 0; k < Bins; k++)
                {
                    double total = 1e-10, own = 0;
                    foreach (var (stem, e) in estimates)
                    {
                        double v = e[c, f / Block, f % Block, k];
                        total += v * v;
                        if (stem == "drums")
                            own = v * v;
                    }
                    mask[k] = (own + 1e-10 / 4) / total;
                    mean += mask[k];
                }
                mean /= Bins;
                for (var k = Bins; k < Half; k++)
                    mask[k] = mean; // the band above the networks: the frame's mean ("average", not zeros)

                Frame(channels[c], f, window, re, im);
                Fft.Transform(re, im, false);
                for (var k = 0; k < Half; k++)
                {
                    (dRe[k], dIm[k]) = (re[k] * mask[k], im[k] * mask[k]);
                    (re[k], im[k]) = (re[k] - dRe[k], im[k] - dIm[k]); // the rest: the mix less the drums
                }
                for (var k = Half; k < NFft; k++) // Hermitian: a real signal comes back
                {
                    (dRe[k], dIm[k]) = (dRe[NFft - k], -dIm[NFft - k]);
                    (re[k], im[k]) = (re[NFft - k], -im[NFft - k]);
                }
                Fft.Transform(dRe, dIm, true);
                Fft.Transform(re, im, true);
                var at = f * Hop;
                for (var i = 0; i < NFft; i++)
                {
                    drumsOut[at + i] += dRe[i] * window[i];
                    restOut[at + i] += re[i] * window[i];
                    wsum[at + i] += window[i] * window[i];
                }
            }
            var (d, r) = c == 0 ? (drums.Left, rest.Left) : (drums.Right, rest.Right);
            for (var i = 0; i < length; i++)
            {
                var ws = wsum[Pad + i];
                d[i] = ws > 1e-8 ? (float)(drumsOut[Pad + i] / ws) : 0;
                r[i] = ws > 1e-8 ? (float)(restOut[Pad + i] / ws) : 0;
            }
        }
        foreach (var h in held)
            h.Dispose();
        return (drums, rest);
    }

    // Frame f of the signal with 3072 zeros in front, windowed.
    private static void Frame(float[] x, int f, float[] window, double[] re, double[] im)
    {
        var start = f * Hop - Pad;
        for (var i = 0; i < NFft; i++)
        {
            var j = start + i;
            re[i] = j >= 0 && j < x.Length ? x[j] * window[i] : 0;
            im[i] = 0;
        }
    }
}

/// <summary>An in-place radix-2 complex FFT (the inverse scales by 1/n).</summary>
public static class Fft
{
    public static void Transform(double[] re, double[] im, bool inverse)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = 2 * Math.PI / len * (inverse ? 1 : -1);
            var (wr, wi) = (Math.Cos(angle), Math.Sin(angle));
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    var (ar, ai) = (re[i + k], im[i + k]);
                    var (br, bi) = (re[i + k + len / 2] * cr - im[i + k + len / 2] * ci, re[i + k + len / 2] * ci + im[i + k + len / 2] * cr);
                    (re[i + k], im[i + k]) = (ar + br, ai + bi);
                    (re[i + k + len / 2], im[i + k + len / 2]) = (ar - br, ai - bi);
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
        if (inverse)
            for (var i = 0; i < n; i++)
            {
                re[i] /= n;
                im[i] /= n;
            }
    }
}

/// <summary>Band energies per 2048-sample frame (hop 1024) and how much a version removed against the mix.</summary>
public static class Bleed
{
    private const int NFft = 2048, Hop = 1024, Rate = 44100;

    public static double[] BandEnergy(float[] x, double lo, double hi)
    {
        var frames = Math.Max(0, (x.Length - NFft) / Hop + 1);
        var e = new double[frames];
        var re = new double[NFft];
        var im = new double[NFft];
        var (k0, k1) = ((int)(lo * NFft / Rate), (int)Math.Ceiling(hi * NFft / Rate));
        for (var f = 0; f < frames; f++)
        {
            for (var i = 0; i < NFft; i++)
            {
                re[i] = x[f * Hop + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / NFft));
                im[i] = 0;
            }
            Fft.Transform(re, im, false);
            for (var k = k0; k <= k1; k++)
                e[f] += re[k] * re[k] + im[k] * im[k];
        }
        return e;
    }

    public static int[] Loudest(double[] e, double share) =>
        [.. Enumerable.Range(0, e.Length).OrderByDescending(i => e[i]).Take(Math.Max(1, (int)(e.Length * share)))];

    public static int[] Quietest(double[] e, double share) =>
        [.. Enumerable.Range(0, e.Length).OrderBy(i => e[i]).Take(Math.Max(1, (int)(e.Length * share)))];

    // Energy of the mix over energy of the version at the given frames, in dB: how much was taken away there.
    public static double Db(double[] mix, double[] version, int[] at) =>
        10 * Math.Log10(at.Sum(i => mix[i]) / Math.Max(1e-12, at.Sum(i => version[i])));
}
