using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace Drumpilot.Audio;

/// <summary>
/// The spoken count-in ("one, two, three, four", #20): generated on this PC with the Windows speech synthesizer, so no voice
/// recordings are shipped (the owner asked for a clean license). Leading silence is trimmed so each word starts on its beat.
/// </summary>
[SupportedOSPlatform("windows")]
public static class SpokenNumbers
{
    private static readonly string[] Words =
        ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];

    /// <summary>Samples for 1…<paramref name="count"/> (beyond twelve the numbers repeat from one). Slow: call off the UI thread.</summary>
    public static float[][] Render(int count, int sampleRate)
    {
        const int SpeechRate = 22050;
        using var synth = new SpeechSynthesizer { Rate = 3 }; // fast enough for one word per beat at 200 bpm
        var result = new float[Math.Min(count, Words.Length)][];
        for (var i = 0; i < result.Length; i++)
        {
            using var stream = new MemoryStream();
            synth.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(SpeechRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synth.Speak(Words[i]);
            synth.SetOutputToNull();
            var bytes = stream.ToArray();
            var samples = new float[bytes.Length / 2];
            for (var s = 0; s < samples.Length; s++)
                samples[s] = BitConverter.ToInt16(bytes, 2 * s) / 32768f;
            result[i] = ClickSounds.Normalize(ClickSounds.Resample(ClickSounds.Trim(samples), SpeechRate, sampleRate));
        }
        return result;
    }
}
