using Drumpilot.Audio;

namespace Drumpilot.Audio.Tests;

public class AudioOutputTests
{
    [Theory]
    [InlineData(64, 2048, 128, -1, new[] { 64, 128, 256, 512, 1024, 2048 })] // powers of two
    [InlineData(384, 384, 384, 0, new[] { 384 })] // fixed size (Realtek)
    [InlineData(64, 2048, 512, 8, new[] { 64, 128, 256, 512, 1024, 2048 })] // steps of 8 (ASIO4ALL): the powers of two that fit
    [InlineData(48, 960, 144, 48, new[] { 144 })] // steps of 48: no power of two fits, the preferred size stays
    public void Buffer_sizes_follow_the_ASIO_granularity(int min, int max, int preferred, int granularity, int[] expected)
    {
        AsioDriverInfo.BufferSizesFor(min, max, preferred, granularity).ShouldBe(expected);
    }

    [Fact]
    public void Channel_pairs_start_at_every_second_output()
    {
        Info(outputs: 4).ChannelPairs.ShouldBe([0, 2]);
        Info(outputs: 3).ChannelPairs.ShouldBe([0, 2]); // the last one is mono
        Info(outputs: 1).ChannelPairs.ShouldBe([0]);
    }

    [Fact]
    public void Status_reports_the_output_latency_in_milliseconds() =>
        new AudioOutputStatus(48000, 128, 240).OutputLatencyMs.ShouldBe(5.0);

    [Fact]
    public void Test_tone_is_a_soft_edged_sine_followed_by_silence()
    {
        var tone = new TestTone(48000, channels: 2, seconds: 0.1);
        var buffer = new float[2 * 9600];
        tone.Read(buffer).ShouldBe(buffer.Length);
        buffer[0].ShouldBe(0f); // fades in
        buffer[1].ShouldBe(buffer[0]); // both channels carry the same signal
        buffer.Take(2 * 4800).Max().ShouldBeInRange(0.24f, 0.25f);
        buffer.Skip(2 * 4800).ShouldAllBe(v => v == 0f); // after 0.1 s: silence, but still delivered
    }

    [Fact]
    public void Test_tone_with_amplitude_zero_is_silent() =>
        ReadAll(new TestTone(44100, channels: 1, amplitude: 0)).ShouldAllBe(v => v == 0f);

    private static float[] ReadAll(TestTone tone)
    {
        var buffer = new float[44100];
        tone.Read(buffer);
        return buffer;
    }

    private static AsioDriverInfo Info(int outputs) => new("Test", outputs, 48000, [48000], [128], 128);
}
