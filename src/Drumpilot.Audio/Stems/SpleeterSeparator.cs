using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Drumpilot.Audio.Stems;

/// <summary>
/// The bundled fallback (ADR-0008): Deezer's Spleeter 4stems (MIT) as four ONNX networks that estimate the magnitudes of a stem.
/// Our code does the rest, as Spleeter does:
/// - STFT 4096 / hop 1024 with a periodic Hann window and 3072 zeros in front.
/// - The networks see the first 1024 bins (up to 11 kHz) in blocks of 512 frames, one block at a time (the blocks are separate).
/// - The drums mask is the drums estimate's square over the sum of all four squares; above 1024 bins each frame uses its mean.
/// - The drumless spectrum is the mix × (1 − mask), back with weighted overlap-add.
/// </summary>
public sealed class SpleeterSeparator : IDrumSeparator
{
    internal const int NFft = 4096, Hop = 1024, Pad = NFft - Hop, Bins = 1024, Block = 512, Half = NFft / 2 + 1;
    internal static readonly string[] Stems = ["drums", "bass", "other", "vocals"];

    /// <summary>The magnitudes a network estimates for its stem from the mix's: both shaped [2, 1, 512, 1024].</summary>
    internal delegate float[] Network(string stem, DenseTensor<float> magnitudes);

    private readonly Network _network;
    private readonly Dictionary<string, InferenceSession> _sessions = [];

    /// <summary>Loads <c>{drums,bass,other,vocals}.fp16.onnx</c> from <paramref name="directory"/>.</summary>
    /// <exception cref="FileNotFoundException">A model is missing.</exception>
    public SpleeterSeparator(string directory)
    {
        try
        {
            var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            foreach (var stem in Stems)
            {
                var path = Path.Combine(directory, stem + ".fp16.onnx");
                if (!File.Exists(path))
                    throw new FileNotFoundException($"The Spleeter model {stem}.fp16.onnx is missing.", path);
                _sessions[stem] = new InferenceSession(path, options);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
        _network = (stem, x) =>
        {
            using var results = _sessions[stem].Run([NamedOnnxValue.CreateFromTensor("x", x)]);
            return [.. results[0].AsTensor<float>()];
        };
    }

    internal SpleeterSeparator(Network network) => _network = network;

    public string Key => DrumModels.Spleeter;

    public float[] RemoveDrums(float[] stereo, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var length = stereo.Length / 2;
        var frames = (Pad + length + Hop - 1) / Hop;
        var blocks = (frames + Block - 1) / Block;
        var window = new double[NFft];
        for (var i = 0; i < NFft; i++)
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / NFft); // periodic Hann
        var output = new float[2 * (frames * Hop + NFft)]; // interleaved, with the 3072 zeros in front
        var wsum = new float[frames * Hop + NFft];
        for (var f = 0; f < frames; f++)
            for (var i = 0; i < NFft; i++)
                wsum[f * Hop + i] += (float)(window[i] * window[i]);

        var re = new double[2, Block, Half];
        var im = new double[2, Block, Half];
        var fr = new double[NFft];
        var fi = new double[NFft];
        for (var b = 0; b < blocks; b++)
        {
            cancel.ThrowIfCancellationRequested();
            var first = b * Block;
            var count = Math.Min(Block, frames - first);
            var magnitudes = new DenseTensor<float>([2, 1, Block, Bins]);
            for (var c = 0; c < 2; c++)
                for (var j = 0; j < count; j++)
                {
                    var start = (first + j) * Hop - Pad;
                    for (var i = 0; i < NFft; i++)
                    {
                        var s = start + i;
                        fr[i] = s >= 0 && s < length ? stereo[2 * s + c] * window[i] : 0;
                        fi[i] = 0;
                    }
                    Fft.Transform(fr, fi, false);
                    for (var k = 0; k < Half; k++)
                        (re[c, j, k], im[c, j, k]) = (fr[k], fi[k]);
                    for (var k = 0; k < Bins; k++)
                        magnitudes[c, 0, j, k] = (float)Math.Sqrt(fr[k] * fr[k] + fi[k] * fi[k]);
                }
            var estimates = Stems.Select(stem => _network(stem, magnitudes)).ToArray(); // [2, 1, 512, 1024] flattened

            for (var c = 0; c < 2; c++)
                for (var j = 0; j < count; j++)
                {
                    // Drumless = the mix × (1 − drums mask); above the networks' 1024 bins the frame's mean mask.
                    double mean = 0;
                    var keep = new double[Half];
                    for (var k = 0; k < Bins; k++)
                    {
                        var at = (c * Block + j) * Bins + k;
                        double total = 1e-10;
                        foreach (var e in estimates)
                            total += (double)e[at] * e[at];
                        double drums = estimates[0][at];
                        var mask = (drums * drums + 1e-10 / 4) / total;
                        keep[k] = 1 - mask;
                        mean += mask;
                    }
                    mean /= Bins;
                    for (var k = Bins; k < Half; k++)
                        keep[k] = 1 - mean;
                    for (var k = 0; k < Half; k++)
                        (fr[k], fi[k]) = (re[c, j, k] * keep[k], im[c, j, k] * keep[k]);
                    for (var k = Half; k < NFft; k++)
                        (fr[k], fi[k]) = (fr[NFft - k], -fi[NFft - k]); // Hermitian: a real signal comes back
                    Fft.Transform(fr, fi, true);
                    var offset = (first + j) * Hop;
                    for (var i = 0; i < NFft; i++)
                        output[2 * (offset + i) + c] += (float)(fr[i] * window[i]);
                }
            progress?.Report((b + 1.0) / blocks);
        }

        var result = new float[2 * length];
        for (var i = 0; i < length; i++)
        {
            var w = wsum[Pad + i];
            if (w <= 1e-8f)
                continue;
            result[2 * i] = output[2 * (Pad + i)] / w;
            result[2 * i + 1] = output[2 * (Pad + i) + 1] / w;
        }
        return result;
    }

    public void Dispose()
    {
        foreach (var session in _sessions.Values)
            session.Dispose();
        _sessions.Clear();
    }
}
