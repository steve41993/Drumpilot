namespace Drumpilot.Audio.Stems;

/// <summary>
/// Removes the drums from a recording (#68, ADR-0008): stereo at <see cref="SampleRate"/> in (interleaved L/R), the same length
/// without drums out. Takes a while (seconds to minutes): call it off the UI thread.
/// </summary>
public interface IDrumSeparator : IDisposable
{
    /// <summary>The sample rate the models were trained at: the input is decoded to it.</summary>
    public const int SampleRate = 44100;

    /// <summary>Names the result (<c>spleeter</c>, <c>demucs</c>, <c>demucs-hq</c>), so results of different models never mix.</summary>
    string Key { get; }

    /// <summary>The recording without its drums; <paramref name="progress"/> goes from 0 to 1.</summary>
    float[] RemoveDrums(float[] stereo, IProgress<double>? progress = null, CancellationToken cancel = default);
}

/// <summary>The drum-removal models in order of quality (the best result of a recording is played).</summary>
public static class DrumModels
{
    public const string Own = "own"; // #169: a drumless file the user made elsewhere, aligned by hand
    public const string Spleeter = "spleeter";
    public const string Demucs = "demucs";
    public const string DemucsHigh = "demucs-hq";

    /// <summary>Best first.</summary>
    public static readonly IReadOnlyList<string> ByQuality = [Own, DemucsHigh, Demucs, Spleeter];

    /// <summary>Where the app's bundled Spleeter models are (fetched at build time, ADR-0008).</summary>
    public static string BundledSpleeterDirectory => Path.Combine(AppContext.BaseDirectory, "Models", "Spleeter");
}
