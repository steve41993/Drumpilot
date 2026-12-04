using Drumpilot.Audio;
using Drumpilot.Core.Music;

namespace Drumpilot.Audio.Tests;

public class AudioClockTests
{
    private const long Qpc = 10_000_000; // Stopwatch.Frequency on Windows

    [Fact]
    public void Before_the_first_fit_the_nominal_rate_runs_through_the_latest_callback()
    {
        var clock = new AudioClock(48000, Qpc);
        clock.Record(5_000_000, 0);
        clock.FrameAt(5_000_000 + Qpc / 10).ShouldBe(4800, 1e-9); // 100 ms later
        clock.QpcAt(4800).ShouldBe(5_000_000 + Qpc / 10);
    }

    [Fact]
    public void The_fit_follows_an_audio_clock_that_runs_143_ppm_fast()
    {
        // The UMC case (spike #5): the device plays 48 kHz · (1 + 143e-6) per QPC second; a nominal mapping drifts 34 ms in 4 minutes.
        var clock = new AudioClock(48000, Qpc);
        var trueRate = 48000 * (1 + 143e-6);
        var qpcStart = 123_456_789L;
        long frame = 0;
        for (var i = 0; i < 4000; i++, frame += 128)
            clock.Record(qpcStart + (long)Math.Round(frame / trueRate * Qpc), frame);
        clock.DriftPpm.ShouldBe(143, 0.5);
        // Map a time well after the last callback: still on the true clock (within a tenth of a sample).
        var later = qpcStart + (long)Math.Round((frame + 48000) / trueRate * Qpc);
        clock.FrameAt(later).ShouldBe(frame + 48000, 0.1);
    }

    [Fact]
    public void Burst_jitter_is_averaged_out()
    {
        // Callbacks arrive late in bursts (±0.5 ms around the true time); the mapping error stays far below that.
        var clock = new AudioClock(192000, Qpc);
        var random = new Random(7);
        long frame = 0;
        for (var i = 0; i < 20000; i++, frame += 128)
        {
            var trueQpc = (long)(frame / 192000.0 * Qpc);
            clock.Record(trueQpc + random.Next(0, 10_000), frame); // 0…1 ms late, mean 0.5 ms
        }
        var probe = (long)(frame / 192000.0 * Qpc) + 5000; // the mean lateness is a constant offset
        (clock.FrameAt(probe) - frame).ShouldBe(0, 192000 * 0.0001); // < 0.1 ms
        clock.DriftPpm.ShouldBe(0, 5);
    }

    [Fact]
    public void Qpc_and_frame_mappings_are_inverse()
    {
        var fit = new ClockFit(1_000_000, 500, 0.0048);
        fit.FrameAt(fit.QpcAt(12345.0)).ShouldBe(12345.0, 0.005);
    }
}

public class TransportTests
{
    private long _stream;

    private Transport Create(double bpm = 120) => new(48000, () => _stream, new TempoMap(bpm));

    [Fact]
    public void Playing_advances_with_the_stream_and_stopping_keeps_the_position()
    {
        var transport = Create();
        _stream = 1000;
        transport.Play();
        transport.Position.ShouldBe(0);
        _stream = 1000 + 48000;
        transport.Seconds.ShouldBe(1.0);
        transport.Ticks.ShouldBe(2 * Ticks.PerQuarter, 1e-6); // 120 bpm: two beats per second
        transport.Stop();
        _stream += 9999;
        transport.Position.ShouldBe(48000);
        transport.IsPlaying.ShouldBeFalse();
    }

    [Fact]
    public void Seek_works_in_ticks_and_before_the_song()
    {
        var transport = Create(bpm: 60);
        transport.SeekToTick(-Ticks.PerQuarter); // one beat of count-in
        transport.Position.ShouldBe(-48000);
        transport.Play();
        _stream += 72000;
        transport.Ticks.ShouldBe(Ticks.PerQuarter / 2.0, 1e-6);
    }

    [Fact]
    public void A_new_tempo_map_keeps_the_musical_position()
    {
        var transport = Create(bpm: 120);
        transport.Play();
        _stream = 48000; // beat 2 at 120 bpm
        transport.SetTempoMap(new TempoMap(60));
        transport.Ticks.ShouldBe(2 * Ticks.PerQuarter, 1e-6);
        transport.Position.ShouldBe(2 * 48000);
        _stream += 48000;
        transport.Ticks.ShouldBe(3 * Ticks.PerQuarter, 1e-6);
    }
}

public class LoopTests
{
    private long _stream;

    [Fact]
    public void A_position_reaching_the_loop_end_continues_at_its_start()
    {
        var transport = new Transport(48000, () => _stream, new TempoMap(120)); // a beat is 24 000 frames
        transport.SeekToTick(-Ticks.PerQuarter); // one beat of count-in
        transport.SetLoop(4 * Ticks.PerQuarter, 8 * Ticks.PerQuarter); // bar 2
        transport.Play();
        _stream = 24000 + 8 * 24000 - 1;
        transport.Position.ShouldBe(8 * 24000 - 1); // just before the end
        _stream += 1;
        transport.Position.ShouldBe(4 * 24000); // round 2
        _stream += 4 * 24000 + 100;
        transport.Position.ShouldBe(4 * 24000 + 100); // round 3
        transport.SetLoop(null, null);
        _stream += 4 * 24000;
        transport.Position.ShouldBe(8 * 24000 + 100); // without the loop it plays on
    }

    [Fact]
    public void The_engine_splits_a_buffer_at_the_loop_end()
    {
        var engine = new AudioEngine(48000, timestamp: () => 0, qpcFrequency: 10_000_000);
        var blocks = new List<MixBlock>();
        engine.Mixer.Add("rec", new Recorder(blocks));
        engine.Transport.SetLoop(0, Ticks.PerQuarter / 10.0); // 2 400 frames
        engine.Transport.Play();
        var buffer = new float[2 * 1000];
        for (var i = 0; i < 3; i++)
            engine.Read(buffer);
        blocks.Select(b => (b.SongFrame, b.Frames)).ShouldBe([(0L, 1000), (1000L, 1000), (2000L, 400), (0L, 600)]);
    }

    private sealed class Recorder(List<MixBlock> blocks) : IMixerSource
    {
        public void Mix(Span<float> stereo, in MixBlock block) => blocks.Add(block);
    }
}

public class MixerTests
{
    private sealed class Constant(float left, float right) : IMixerSource
    {
        public MixBlock LastBlock { get; private set; }

        public void Mix(Span<float> stereo, in MixBlock block)
        {
            LastBlock = block;
            for (var i = 0; i < stereo.Length; i += 2)
            {
                stereo[i] += left;
                stereo[i + 1] += right;
            }
        }
    }

    private static MixBlock Block(int frames) => new(0, 0, true, frames, 48000, new TempoMap(120));

    [Fact]
    public void Channels_are_summed_with_their_volume_and_clipped()
    {
        var mixer = new Mixer();
        mixer.Add("a", new Constant(0.25f, 0.5f));
        var b = mixer.Add("b", new Constant(0.25f, 0.5f));
        b.Volume = 0.5f;
        var buffer = new float[8];
        mixer.Render(buffer, Block(4));
        buffer[0].ShouldBe(0.375f);
        buffer[1].ShouldBe(0.75f);

        mixer.MasterVolume = 2f;
        mixer.Render(buffer, Block(4));
        buffer[1].ShouldBe(1f); // clipped
        b.Muted = true;
        mixer.Remove(mixer.Channels[0]);
        mixer.Render(buffer, Block(4));
        buffer.ShouldAllBe(v => v == 0f);
    }

    // Allocates in every block (what an audio source must not do), or takes its time.
    private sealed class Wasteful(int sleepMs = 0) : IMixerSource
    {
        public object? Kept { get; private set; }

        public void Mix(Span<float> stereo, in MixBlock block)
        {
            Kept = new byte[1000];
            if (sleepMs > 0)
                Thread.Sleep(sleepMs);
        }
    }

    [Fact]
    public void The_engine_measures_its_blocks_and_each_channel_against_the_buffers_budget()
    {
        // #206: render times against the budget, overruns, and what the audio thread allocated, per engine and per channel.
        var engine = new AudioEngine(48000);
        var waste = engine.Mixer.Add("waste", new Wasteful());
        var slow = engine.Mixer.Add("slow", new Wasteful(sleepMs: 10));
        var buffer = new float[2 * 48]; // 1 ms of audio: the slow channel overruns it
        for (var i = 0; i < 3; i++)
            engine.Read(buffer);
        engine.Stats.Blocks.ShouldBe(3);
        engine.Stats.Overruns.ShouldBe(3);
        engine.Stats.MaxRenderMs.ShouldBeGreaterThan(5);
        engine.Stats.AllocatedBytes.ShouldBeGreaterThanOrEqualTo(2 * 3 * 1000);
        engine.Stats.AllocatingBlocks.ShouldBe(3);
        waste.AllocatedBytes.ShouldBeGreaterThanOrEqualTo(3 * 1000);
        slow.MaxRenderMs.ShouldBeGreaterThan(5);
        waste.AverageRenderMs.ShouldBeLessThan(slow.AverageRenderMs);

        engine.Stats.Reset(); // a new play: counted from its next block
        slow.Muted = true;
        engine.Read(buffer);
        engine.Stats.Blocks.ShouldBe(1);
        engine.Stats.Overruns.ShouldBe(0);
        slow.ResetStats();
        slow.MaxRenderMs.ShouldBe(0);
    }

    [Fact]
    public void Each_late_block_is_logged_with_the_collections_since_the_block_before() // #226
    {
        // A crackle is a block that came late or took too long; whether a GC ran just before tells whether its pause was the cause.
        var engine = new AudioEngine(48000);
        var buffer = new float[2 * 4800]; // 100 ms of audio: a generous budget, so only the delay below is late
        engine.Read(buffer);
        engine.Stats.Glitches.ShouldBe(0);

        Thread.Sleep(200);
        GC.Collect(); // a full collection between the two callbacks
        engine.Read(buffer);
        var glitch = engine.Stats.RecentGlitches().ShouldHaveSingleItem();
        glitch.GapMs.ShouldBeGreaterThan(150);
        glitch.Collections.ShouldBeGreaterThanOrEqualTo(1);
        glitch.Gen2.ShouldBeGreaterThanOrEqualTo(1);
        double.IsNaN(glitch.SongSeconds).ShouldBeTrue(); // stopped: no song position
        engine.Stats.GlitchesWithGc.ShouldBe(1);

        engine.Stats.Reset();
        engine.Read(buffer);
        engine.Stats.Glitches.ShouldBe(0);
        engine.Stats.RecentGlitches().ShouldBeEmpty();
    }
}

public class SoloTests
{
    private sealed class Constant(float value) : IMixerSource
    {
        public void Mix(Span<float> stereo, in MixBlock block) => stereo.Fill(value);
    }

    [Fact]
    public void A_soloed_channel_silences_the_others_but_not_the_metronome()
    {
        var mixer = new Mixer();
        mixer.Add("Metronome", new Constant(0.1f), ignoresSolo: true);
        var drums = mixer.Add("Drums", new Constant(0.2f));
        mixer.Add("Bass", new Constant(0.4f));
        var buffer = new float[4];
        var block = new MixBlock(0, 0, true, 2, 48000, new TempoMap(120));
        mixer.Render(buffer, block);
        buffer[0].ShouldBe(0.7f, 1e-6f);
        drums.Solo = true;
        mixer.Render(buffer, block);
        buffer[0].ShouldBe(0.3f, 1e-6f); // drums + metronome, the bass is silent
    }
}

public class SampleRingTests
{
    [Fact]
    public void Samples_come_out_in_order_across_the_wrap()
    {
        var ring = new SampleRing(8);
        ring.Write([1, 2, 3, 4, 5, 6]).ShouldBe(6);
        var out4 = new float[4];
        ring.Read(out4).ShouldBe(4);
        out4.ShouldBe([1f, 2, 3, 4]);
        ring.Write([7, 8, 9, 10, 11, 12, 13]).ShouldBe(6); // only 6 fit
        var all = new float[10];
        ring.Read(all).ShouldBe(8);
        all.Take(8).ShouldBe([5f, 6, 7, 8, 9, 10, 11, 12]);
        ring.Available.ShouldBe(0);
    }

    [Fact]
    public void A_ring_source_counts_underruns()
    {
        var ring = new SampleRing(64);
        ring.Write(Enumerable.Repeat(0.5f, 6).ToArray());
        var source = new RingSource(ring);
        var stereo = new float[8];
        source.Mix(stereo, new MixBlock(0, 0, true, 4, 48000, new TempoMap(120)));
        stereo.ShouldBe([0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0, 0]);
        source.Underruns.ShouldBe(1);
    }
}

public class AudioEngineTests
{
    private const long Qpc = 10_000_000;
    private long _now = 1_000_000;

    private sealed class Recorder : IMixerSource
    {
        public List<MixBlock> Blocks { get; } = [];

        public void Mix(Span<float> stereo, in MixBlock block)
        {
            Blocks.Add(block);
            stereo.Fill(0.1f);
        }
    }

    private AudioEngine Create(int channels = 2) => new(48000, channels, () => _now, Qpc);

    // One device callback of 480 frames (10 ms) at the true time.
    private void Callback(AudioEngine engine, float[] buffer)
    {
        engine.Read(buffer);
        _now += Qpc / 100;
    }

    [Fact]
    public void Callbacks_render_the_mixer_at_the_song_position()
    {
        var engine = Create();
        var recorder = new Recorder();
        engine.Mixer.Add("rec", recorder);
        var buffer = new float[2 * 480];
        Callback(engine, buffer);
        engine.Transport.Play();
        Callback(engine, buffer);
        Callback(engine, buffer);

        recorder.Blocks.Select(b => (b.StreamFrame, b.SongFrame, b.Playing)).ShouldBe([(0L, 0L, false), (480L, 0L, true), (960L, 480L, true)]);
        buffer.ShouldAllBe(v => v == 0.1f);
        engine.StreamFrame.ShouldBe(1440);
    }

    [Fact]
    public void A_midi_timestamp_maps_to_song_time_and_ticks()
    {
        var engine = Create();
        var buffer = new float[2 * 480];
        engine.Transport.Play();
        for (var i = 0; i < 200; i++) // 2 s
            Callback(engine, buffer);
        // A hit 0.5 s after playback started.
        var hit = 1_000_000 + Qpc / 2;
        engine.SongSecondsAt(hit).ShouldBe(0.5, 1e-4);
        engine.SongTicksAt(hit).ShouldBe(Ticks.PerQuarter, 0.1); // 120 bpm: one beat
        ((double)engine.QpcAtSongFrame(24000)).ShouldBe(hit, 10);
    }

    [Fact]
    public void A_mono_device_gets_the_mix_folded_down()
    {
        var engine = Create(channels: 1);
        engine.Mixer.Add("rec", new Recorder());
        var buffer = new float[480];
        engine.Read(buffer);
        buffer.ShouldAllBe(v => Math.Abs(v - 0.1f) < 1e-6);
    }
}
