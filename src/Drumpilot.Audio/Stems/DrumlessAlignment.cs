namespace Drumpilot.Audio.Stems;

/// <summary>Where a drumless file lies in the recording (#169): its start, and how far the two drift apart over the song.</summary>
/// <param name="OffsetMs">The drumless file's first sample plays this many ms into the recording (negative: before it starts).</param>
/// <param name="DriftMs">The offset at the end less the one at the start: near 0 for the same recording, large for another one.</param>
public sealed record DrumlessOffset(double OffsetMs, double DriftMs)
{
    /// <summary>More drift than this and the two are not the same recording (another edit, another tempo).</summary>
    public const double MaxDriftMs = 40;

    public bool Drifts => Math.Abs(DriftMs) > MaxDriftMs;
}

/// <summary>
/// Lines up a drumless file from elsewhere (UVR, MVSEP, another upload of the song, #169) with the recording. A drumless version of
/// the same master is contained in the recording (recording = drums + the rest), so their waveforms correlate sharply where they
/// are aligned. First the waveforms at ≈ 2 kHz over ±60 s (by FFT), then the samples at 44.1 kHz around the best lag. Loudness
/// envelopes are not enough: in a rock recording they follow the drums, which the drumless file does not have (a beat pattern
/// then matches half a beat off).
/// </summary>
public static class DrumlessAlignment
{
    private const int Factor = 22; // 44.1 kHz → ≈ 2 kHz
    private const int MaxLagSeconds = 60;

    /// <summary>The offset of <paramref name="drumless"/> in <paramref name="recording"/>; both interleaved stereo at 44.1 kHz.</summary>
    public static DrumlessOffset Find(float[] recording, float[] drumless, CancellationToken cancel = default)
    {
        var (rec, dry) = (Mono(recording), Mono(drumless));
        var (recLow, dryLow) = (Decimate(rec), Decimate(dry));
        var maxLag = MaxLagSeconds * IDrumSeparator.SampleRate / Factor;
        var size = 1;
        while (size < recLow.Length + dryLow.Length)
            size <<= 1;
        var (recRe, recIm) = Spectrum(recLow, 0, recLow.Length, size);
        cancel.ThrowIfCancellationRequested();
        int Lag(int from, int to) => BestLag(recRe, recIm, dryLow, from, to, size, recLow.Length, maxLag, cancel);
        var coarse = Lag(0, dryLow.Length);
        // Drift: the first and the last third of the drumless file on their own.
        var third = dryLow.Length / 3;
        var (start, end) = (Lag(0, third), Lag(dryLow.Length - third, dryLow.Length));
        var fine = Refine(rec, dry, (long)coarse * Factor, cancel);
        return new DrumlessOffset(fine * 1000.0 / IDrumSeparator.SampleRate, (end - start) * Factor * 1000.0 / IDrumSeparator.SampleRate);
    }

    /// <summary>
    /// The drumless file moved by <paramref name="offsetMs"/> and cut or padded to <paramref name="frames"/>, so that its frame i plays
    /// with the recording's frame i (interleaved stereo).
    /// </summary>
    public static float[] Shift(float[] drumless, long frames, double offsetMs, int sampleRate)
    {
        var shift = (long)Math.Round(offsetMs * sampleRate / 1000);
        var result = new float[2 * frames];
        var available = drumless.Length / 2;
        for (long i = Math.Max(0, shift); i < frames; i++)
        {
            var source = i - shift;
            if (source >= available)
                break;
            result[2 * i] = drumless[2 * source];
            result[2 * i + 1] = drumless[2 * source + 1];
        }
        return result;
    }

    private static float[] Mono(float[] stereo)
    {
        var mono = new float[stereo.Length / 2];
        for (var i = 0; i < mono.Length; i++)
            mono[i] = 0.5f * (stereo[2 * i] + stereo[2 * i + 1]);
        return mono;
    }

    // The average of every Factor samples (a crude low-pass, enough for finding the lag).
    private static double[] Decimate(float[] mono)
    {
        var low = new double[mono.Length / Factor];
        for (var i = 0; i < low.Length; i++)
        {
            double sum = 0;
            for (var k = i * Factor; k < (i + 1) * Factor; k++)
                sum += mono[k];
            low[i] = sum / Factor;
        }
        return low;
    }

    private static (double[] Re, double[] Im) Spectrum(double[] signal, int from, int to, int size)
    {
        var (re, im) = (new double[size], new double[size]);
        Array.Copy(signal, from, re, 0, to - from);
        Fft.Transform(re, im, inverse: false);
        return (re, im);
    }

    // The lag L (decimated samples) where recording[k + L] best matches drumless[k] for k in [from, to): the peak of their
    // cross-correlation, R · conj(D), back in time.
    private static int BestLag(double[] recRe, double[] recIm, double[] drumless, int from, int to, int size, int recordingLength, int maxLag,
        CancellationToken cancel)
    {
        var (re, im) = Spectrum(drumless, from, to, size);
        cancel.ThrowIfCancellationRequested();
        for (var i = 0; i < size; i++)
            (re[i], im[i]) = (recRe[i] * re[i] + recIm[i] * im[i], recIm[i] * re[i] - recRe[i] * im[i]);
        Fft.Transform(re, im, inverse: true);
        // re[P] = Σ_j rec[j + P] · segment[j] with segment[j] = drumless[from + j], so L = P − from (P negative wraps around).
        // Only lags where the two overlap (the FFT is long enough for those not to wrap around), and at most ±60 s.
        var (best, bestScore) = (0, double.NegativeInfinity);
        for (var lag = Math.Max(-maxLag, 1 - to); lag <= Math.Min(maxLag, recordingLength - from - 1); lag++)
        {
            var p = lag + from;
            var index = ((p % size) + size) % size;
            if (re[index] > bestScore)
                (best, bestScore) = (lag, re[index]);
        }
        return best;
    }

    // The sample lag near `around` where five seconds of the drumless file (from its loudest part) match the recording best.
    private static long Refine(float[] recording, float[] drumless, long around, CancellationToken cancel)
    {
        const int Window = 5 * 44100, Search = 2 * Factor;
        var start = LoudestWindow(drumless, Window);
        var (best, bestScore) = (around, double.NegativeInfinity);
        for (var lag = around - Search; lag <= around + Search; lag++)
        {
            cancel.ThrowIfCancellationRequested();
            double score = 0;
            for (var k = start; k < start + Window && k < drumless.Length; k++)
            {
                var r = k + lag;
                if (r >= 0 && r < recording.Length)
                    score += recording[r] * drumless[k];
            }
            if (score > bestScore)
                (best, bestScore) = (lag, score);
        }
        return best;
    }

    private static int LoudestWindow(float[] mono, int window)
    {
        if (mono.Length <= window)
            return 0;
        var (best, bestSum) = (0, -1.0);
        for (var start = 0; start + window <= mono.Length; start += window / 2)
        {
            double sum = 0;
            for (var i = start; i < start + window; i += 16)
                sum += Math.Abs(mono[i]);
            if (sum > bestSum)
                (best, bestSum) = (start, sum);
        }
        return best;
    }
}
