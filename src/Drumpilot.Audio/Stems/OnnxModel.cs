using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Drumpilot.Audio.Stems;

/// <summary>
/// An ONNX model, and the only code that opens and runs one. Microsoft's official Windows builds of ONNX Runtime record trace events by
/// default, which Windows may send to Microsoft; they are turned off here, as PRIVACY.md says. Once is not enough: a trace session that
/// starts meanwhile turns them on again (ORT_TL_EtwEnableCallback in ONNX Runtime 1.22), so it happens before every load and run. One event with
/// the runtime's version comes when the runtime starts, before it can be told anything.
/// </summary>
internal sealed class OnnxModel : IDisposable
{
    private readonly InferenceSession _session;

    /// <exception cref="OnnxRuntimeException">The file is not an ONNX model.</exception>
    public OnnxModel(string path)
    {
        TurnTelemetryOff();
        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _session = new InferenceSession(path, options);
    }

    /// <summary>Whether the model has this input and output, with these shapes.</summary>
    public bool Has(string input, int[] inputShape, string output, int[] outputShape) =>
        _session.InputMetadata.TryGetValue(input, out var i) && i.Dimensions.SequenceEqual(inputShape)
        && _session.OutputMetadata.TryGetValue(output, out var o) && o.Dimensions.SequenceEqual(outputShape);

    /// <summary>Runs the model on one input; <paramref name="read"/> takes what it needs from the first output, which is gone afterwards.</summary>
    public float[] Run(string input, DenseTensor<float> tensor, Func<Tensor<float>, float[]> read)
    {
        TurnTelemetryOff();
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(input, tensor)]);
        return read(results[0].AsTensor<float>());
    }

    public void Dispose() => _session.Dispose();

    private static void TurnTelemetryOff() => OrtEnv.Instance().DisableTelemetryEvents();
}
