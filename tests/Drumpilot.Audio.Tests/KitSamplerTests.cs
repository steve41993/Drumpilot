using System.Diagnostics;
using Drumpilot.Core.Music;

namespace Drumpilot.Audio.Tests;

/// <summary>#75: the kit heard through Drumpilot.</summary>
public sealed class KitSamplerTests
{
    private const int Rate = 48000, Block = 128;
    private static readonly byte[] SoundFont = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sonivox.sf2"));
    private static readonly Lazy<KitSounds> Rendered = new(() => KitSounds.FromSoundFont(SoundFont, Rate, [36, 38, 42, 46, 49], cancel: CancellationToken.None));

    // Mixes from <paramref name="streamFrame"/> in blocks of the engine's size, as the audio thread does.
    private static float[] Mix(KitSampler sampler, long streamFrame, int frames = Block)
    {
        var all = new float[frames * 2];
        for (var done = 0; done < frames; done += Block)
        {
            var buffer = new float[Block * 2];
            sampler.Mix(buffer, new MixBlock(streamFrame + done, 0, false, Block, Rate, new TempoMap(120)));
            buffer.AsSpan(0, Math.Min(Block, frames - done) * 2).CopyTo(all.AsSpan(done * 2));
        }
        return all;
    }

    private static int FirstSound(float[] stereo) => Array.FindIndex(stereo, s => s != 0) / 2;

    [Fact]
    public void A_soundfont_renders_trimmed_strikes_per_velocity()
    {
        var watch = Stopwatch.StartNew();
        var sounds = Rendered.Value;
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        sounds.Keys.Keys.Order().ShouldBe([36, 38, 42, 46, 49]);
        foreach (var layers in sounds.Keys.Values)
        {
            layers.Select(l => l.Velocity).ShouldBe(KitSounds.Velocities);
            layers.ShouldAllBe(l => l.Stereo.Length > 0 && l.Stereo.Length % 2 == 0);
            // Louder strikes are louder.
            var peaks = layers.Select(l => l.Stereo.Max(Math.Abs)).ToList();
            peaks.ShouldBe(peaks.Order().ToList());
        }
        // A kick is short, a crash rings on; neither keeps the whole slot of silence.
        sounds.Keys[36][2].Stereo.Length.ShouldBeLessThan(sounds.Keys[49][2].Stereo.Length);
        sounds.Keys[49][2].Stereo.Length.ShouldBeLessThan(4 * Rate * 2);
    }

    [Fact]
    public void A_hit_sounds_one_buffer_after_its_frame()
    {
        var sampler = new KitSampler { Sounds = Rendered.Value };
        Mix(sampler, 0); // the engine's buffer size is known from here on
        sampler.Hit(150, 38, 100);
        Mix(sampler, Block).ShouldAllBe(s => s == 0); // frames 128–255: the hit at 150 plays at 278
        var next = Mix(sampler, 2 * Block);
        var lead = FirstSound(Rendered.Value.Find(38, 100)!.Value.Layer.Stereo); // the strike's own first silent frames
        FirstSound(next).ShouldBe(150 + Block - 2 * Block + lead); // frame 278 of the block starting at 256
        sampler.ActiveVoices.ShouldBe(1);
    }

    [Fact]
    public void Harder_hits_are_louder_and_a_choke_fades_the_sound_out()
    {
        var sampler = new KitSampler { Sounds = Rendered.Value };
        Mix(sampler, 0);
        sampler.Hit(0, 49, 30);
        var soft = Mix(sampler, Block, 4 * Block).Max(Math.Abs);
        sampler.Stop(Block, 49);
        Mix(sampler, 5 * Block, 8 * Block);
        sampler.ActiveVoices.ShouldBe(0); // faded within 10 ms

        sampler.Hit(10 * Block, 49, 127);
        var loud = Mix(sampler, 11 * Block, 4 * Block).Max(Math.Abs);
        loud.ShouldBeGreaterThan(soft * 2);
    }

    [Fact]
    public void An_empty_strike_stays_silent()
    {
        // #233: a SoundFont without a drum renders nothing for it; playing it read past the end of the array.
        var sampler = new KitSampler { Sounds = new KitSounds(Rate, new Dictionary<int, KitLayer[]> { [38] = [new KitLayer(127, [])] }) };
        Mix(sampler, 0);
        sampler.Hit(0, 38, 100);
        Mix(sampler, Block, 4 * Block).ShouldAllBe(s => s == 0);
        sampler.ActiveVoices.ShouldBe(0);
    }

    [Fact]
    public void Hits_played_while_muted_do_not_sound_on_unmute()
    {
        // #233: a muted channel is not mixed, so its hits waited in the queue and sounded all at once.
        var sampler = new KitSampler { Sounds = Rendered.Value };
        Mix(sampler, 0);
        for (var i = 0; i < 20; i++)
            sampler.Hit(Rate + i * 1000, 49, 100);
        sampler.Hit(10 * Rate - 50, 38, 100); // just now
        Mix(sampler, 10 * Rate, 2 * Block);
        sampler.ActiveVoices.ShouldBe(1);
    }

    [Fact]
    public void A_hit_whose_clock_lags_still_sounds()
    {
        // The frame of a hit is an estimate; only hits that waited while the kit was muted are dropped.
        var sampler = new KitSampler { Sounds = Rendered.Value };
        Mix(sampler, 10 * Rate, 2 * Block);
        sampler.Hit(9 * Rate, 38, 100);
        Mix(sampler, 10 * Rate + 2 * Block, 2 * Block);
        sampler.ActiveVoices.ShouldBe(1);
    }

    [Fact]
    public void Variants_of_a_strength_take_turns()
    {
        KitLayer Layer(int velocity, float value) => new(velocity, [value, value]);
        var sounds = new KitSounds(Rate, new Dictionary<int, KitLayer[]> { [38] = [Layer(60, 1), Layer(60, 2), Layer(127, 3), Layer(127, 4), Layer(127, 5)] });
        float At(int velocity, int round) => sounds.Find(38, velocity, round)!.Value.Layer.Stereo[0];
        Enumerable.Range(0, 4).Select(r => At(60, r)).ShouldBe([1, 2, 1, 2]);
        Enumerable.Range(0, 4).Select(r => At(61, r)).ShouldBe([3, 4, 5, 3]);
        At(61, -1).ShouldBe(5);
        sounds.Find(38, 100);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            sounds.Find(38, 100, i);
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0); // it runs on the audio thread
    }

    [Fact]
    public void Unknown_keys_and_no_sounds_stay_silent()
    {
        var sampler = new KitSampler();
        sampler.Hit(0, 38, 100);
        Mix(sampler, 0).ShouldAllBe(s => s == 0);
        sampler.Sounds = Rendered.Value;
        sampler.Hit(Block, 99, 100);
        Mix(sampler, Block, 4 * Block).ShouldAllBe(s => s == 0);
    }
}

