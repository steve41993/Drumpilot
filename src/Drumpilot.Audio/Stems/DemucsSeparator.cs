using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Drumpilot.Audio.Stems;

/// <summary>
/// An HTDemucs ONNX file the user downloads and selects themselves (ADR-0008: research-only weights, never bundled). The
/// htdemucs_ft drums specialist works, and so does any HTDemucs export with the same input and output: input <c>mix</c>
/// (1, 2, 343980) is 7.8 s of raw stereo at 44.1 kHz; output <c>stems</c> (1, 4, 2, 343980) has the drums in row 0.
/// - Segments overlap with linear fades: 25 % (Demucs' default), or 50 % with <paramref name="high"/>.
/// - <paramref name="high"/> also separates twice, the second time a quarter second later, and averages (Demucs' "shifts").
/// - Drumless = the mix less the drums, so the other instruments stay exactly as recorded.
/// </summary>
public sealed class DemucsSeparator : IDrumSeparator
{
    internal const int Segment = 343980;

    /// <summary>The drums (planar: left then right, <see cref="Segment"/> each) that a model finds in a segment (planar too).</summary>
    internal delegate float[] SegmentModel(float[] segment);

    private readonly InferenceSession? _session;
    private readonly SegmentModel _model;
    private readonly bool _high;

    /// <exception cref="InvalidDataException">The file is not an HTDemucs model with the expected input and output.</exception>
    public DemucsSeparator(string modelFile, bool high)
    {
        _high = high;
        try
        {
            _session = new InferenceSession(modelFile, new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL });
        }
        catch (OnnxRuntimeException e)
        {
            throw new InvalidDataException($"{Path.GetFileName(modelFile)} is not an ONNX model: {e.Message}", e);
        }
        if (!_session.InputMetadata.TryGetValue("mix", out var input) || !input.Dimensions.SequenceEqual([1, 2, Segment])
            || !_session.OutputMetadata.TryGetValue("stems", out var output) || !output.Dimensions.SequenceEqual([1, 4, 2, Segment]))
        {
            _session.Dispose();
            throw new InvalidDataException($"{Path.GetFileName(modelFile)} is not an HTDemucs model (input \"mix\" 1×2×{Segment}, output \"stems\" 1×4×2×{Segment}).");
        }
        _model = segment =>
        {
            var tensor = new DenseTensor<float>(segment, [1, 2, Segment]);
            using var results = _session.Run([NamedOnnxValue.CreateFromTensor("mix", tensor)]);
            var stems = results[0].AsTensor<float>();
            if (stems is DenseTensor<float> dense)
                return dense.Buffer.Span[..(2 * Segment)].ToArray(); // row 0: the drums
            var drums = new float[2 * Segment];
            for (var c = 0; c < 2; c++)
                for (var i = 0; i < Segment; i++)
                    drums[c * Segment + i] = stems[0, 0, c, i];
            return drums;
        };
    }

    internal DemucsSeparator(SegmentModel model, bool high) => (_model, _high) = (model, high);

    public string Key => _high ? DrumModels.DemucsHigh : DrumModels.Demucs;

    public float[] RemoveDrums(float[] stereo, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var total = stereo.Length / 2;
        var overlap = (int)(Segment * (_high ? 0.5 : 0.25));
        var stride = Segment - overlap;
        var segments = Math.Max(1, (total - overlap + stride - 1) / stride);
        int[] shifts = _high ? [0, IDrumSeparator.SampleRate / 4] : [0];
        // Linear fades where segments overlap, never quite 0; none before the first segment or after the last, so the song's own
        // first and last samples are separated too.
        var ramp = new float[overlap];
        for (var i = 0; i < overlap; i++)
            ramp[i] = (i + 1f) / (overlap + 1);
        float Weight(int i, bool first, bool last) => Math.Min(!first && i < overlap ? ramp[i] : 1, !last && i >= Segment - overlap ? ramp[Segment - 1 - i] : 1);

        var drums = new float[2 * total]; // interleaved, averaged over the shifts
        var done = 0;
        var steps = segments * shifts.Length + shifts.Length;
        foreach (var shift in shifts)
        {
            // The song starts `shift` samples into the input: the segments fall elsewhere, and their seams with them.
            var length = total + shift;
            var sum = new float[2 * length];
            var weight = new float[length];
            var segment = new float[2 * Segment];
            for (var start = 0; start < length; start += stride)
            {
                cancel.ThrowIfCancellationRequested();
                var count = Math.Min(Segment, length - start);
                Array.Clear(segment);
                for (var i = 0; i < count; i++)
                {
                    var s = start + i - shift;
                    if (s < 0)
                        continue;
                    segment[i] = stereo[2 * s];
                    segment[Segment + i] = stereo[2 * s + 1];
                }
                var found = _model(segment);
                var (first, last) = (start == 0, start + Segment >= length);
                for (var i = 0; i < count; i++)
                {
                    var w = Weight(i, first, last);
                    sum[2 * (start + i)] += found[i] * w;
                    sum[2 * (start + i) + 1] += found[Segment + i] * w;
                    weight[start + i] += w;
                }
                progress?.Report(Math.Min(1, ++done / (double)steps));
                if (start + Segment >= length)
                    break;
            }
            for (var i = 0; i < total; i++)
            {
                var w = Math.Max(weight[i + shift], 1e-8f) * shifts.Length;
                drums[2 * i] += sum[2 * (i + shift)] / w;
                drums[2 * i + 1] += sum[2 * (i + shift) + 1] / w;
            }
        }
        var drumless = new float[2 * total];
        for (var i = 0; i < drumless.Length; i++)
            drumless[i] = stereo[i] - drums[i];
        progress?.Report(1);
        return drumless;
    }

    public void Dispose() => _session?.Dispose();
}
