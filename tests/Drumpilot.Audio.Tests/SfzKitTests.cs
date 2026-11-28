using Drumpilot.Core.Music;
using NAudio.Wave;

namespace Drumpilot.Audio.Tests;

/// <summary>#86: sample kits in SFZ format, and the song's drums played with a kit.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")] // MediaFoundation decodes non-WAV samples
public sealed class SfzKitTests : IDisposable
{
    private const int Rate = 48000, Block = 128;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));

    public SfzKitTests() => Directory.CreateDirectory(Path.Combine(_dir, "samples"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    // A decaying tone of the given level, mono, at a rate.
    private void Wav(string name, float level, int rate = 44100, double seconds = 0.5)
    {
        using var writer = new WaveFileWriter(Path.Combine(_dir, "samples", name), WaveFormat.CreateIeeeFloatWaveFormat(rate, 1));
        var frames = (int)(rate * seconds);
        for (var i = 0; i < frames; i++)
            writer.WriteSample(level * MathF.Exp(-6f * i / frames) * MathF.Sin(i * 0.05f));
    }

    private string Kit(string sfz)
    {
        var path = Path.Combine(_dir, "kit.sfz");
        File.WriteAllText(path, sfz);
        return path;
    }

    [Fact]
    public void A_kit_loads_layers_round_robins_and_mixes_microphones()
    {
        Wav("kick_soft.wav", 0.2f);
        Wav("kick_hard_1.wav", 0.8f);
        Wav("kick_hard_2.wav", 0.7f);
        Wav("snare_close.wav", 0.5f);
        Wav("snare_room.wav", 0.25f);
        Wav("snare_release.wav", 0.9f);
        var path = Kit("""
            // A small test kit.
            #define $KICK 36
            <control> default_path=samples/
            <global> volume=0
            <group> key=$KICK hivel=64
            <region> sample=kick_soft.wav
            <group> key=$KICK lovel=65 hivel=127 seq_length=2
            <region> sample=kick_hard_1.wav seq_position=1
            <region> sample=kick_hard_2.wav seq_position=2
            <group> key=d2
            <region> sample=snare_close.wav
            <region> sample=snare_room.wav volume=-6
            <region> sample=snare_release.wav trigger=release
            <region> key=49 sample=missing.wav
            """);

        var kit = SfzKit.Load(path, Rate, [36, 38, 42, 49], TestContext.Current.CancellationToken);
        kit.Curve.ShouldBe(VelocityCurve.Squared);
        kit.Keys.Keys.Order().ShouldBe([36, 38]); // nothing on 42; 49's sample is missing
        kit.Keys[36].Select(l => l.Velocity).ShouldBe([64, 127, 127]); // a soft layer and two round-robin variants of the hard one
        // Resampled from 44.1 to 48 kHz, stereo: 0.5 s → 48 000 samples (the silent tail trimmed off).
        kit.Keys[36][0].Stereo.Length.ShouldBeInRange(40000, 48002);

        // Round robin: the variants take turns.
        var first = kit.Find(36, 120, 0)!.Value.Layer;
        var second = kit.Find(36, 120, 1)!.Value.Layer;
        first.ShouldNotBeSameAs(second);
        kit.Find(36, 120, 2)!.Value.Layer.ShouldBeSameAs(first);
        kit.Find(36, 30)!.Value.Layer.ShouldBeSameAs(kit.Keys[36][0]);
        // Squared velocity: half the velocity, a quarter of the level.
        (kit.Find(36, 127)!.Value.Gain / kit.Find(36, 64)!.Value.Gain).ShouldBeInRange(3.9f, 4.1f);

        // The two microphones of the snare sound as one: close + room at −6 dB, not the release.
        var snare = kit.Keys[38].ShouldHaveSingleItem().Stereo;
        snare.Max(Math.Abs).ShouldBeInRange(0.5f * 0.9f, 0.5f + 0.25f * 0.51f);
    }

    [Fact]
    public void Aria_kits_load_as_set_up_microphones_keyswitch_and_includes()
    {
        Wav("snare_di.wav", 0.4f);
        Wav("snare_oh.wav", 0.4f);
        Wav("snare_room.wav", 0.9f);
        Wav("hat_note.wav", 0.3f);
        Wav("hat_cc.wav", 0.9f);
        Wav("tom.wav", 0.5f);
        Directory.CreateDirectory(Path.Combine(_dir, "data"));
        // Paths of includes, also nested ones, count from the main file's folder.
        File.WriteAllText(Path.Combine(_dir, "data", "macro.txt"), """
            #define $dir samples
            #define $VOL_DI 20        #define $VOL_OH 21
            #define $VOL_ROOM 22
            #define $MIC snare
            #define $PART di
            #include "data/settings.txt"
            """);
        File.WriteAllText(Path.Combine(_dir, "data", "settings.txt"), """
            <control> default_path=$dir/
            set_hdcc$VOL_DI=0.5 set_hdcc$VOL_OH=0.25 set_cc4=127
            """);
        var path = Kit("""
            #include "data/macro.txt"
            <curve> curve_index=9 v000=0 v127=1
            <global> sw_lokey=24 sw_hikey=25 sw_default=24
            <master> key=38 locc$VOL_DI=1 amplitude_oncc$VOL_DI=200
            <region> sample=$MIC_$PART.wav // $MIC_ is not defined: $MIC, then _, then $PART
            <master> key=38 locc$VOL_OH=1 amplitude_oncc$VOL_OH=200 pan=-100
            <region> sample=snare_oh.wav
            <master> key=38 locc$VOL_ROOM=1 amplitude_oncc$VOL_ROOM=200
            <region> sample=snare_room.wav
            <master> key=42
            <region> sw_last=24 sample=hat_note.wav
            <region> sw_last=25 sample=hat_cc.wav
            <region> sw_down=60 sample=hat_cc.wav
            <region> on_locc4=127 sample=hat_cc.wav
            <region> locc4=0 hicc4=43 sample=hat_cc.wav
            <master> key=45 tune=-1200 group_volume=-6 master_volume=6
            <region> sample=tom.wav
            """);

        var kit = SfzKit.Load(path, Rate, [38, 42, 45], TestContext.Current.CancellationToken);

        // The snare: the direct mic at full level (0.5 × 200 %) on both sides, the overhead at half (0.25 × 200 %) panned left; the
        // room mic is switched off (its controller stays 0).
        var snare = kit.Keys[38].ShouldHaveSingleItem().Stereo;
        var left = Enumerable.Range(0, snare.Length / 2).Max(i => Math.Abs(snare[2 * i]));
        var right = Enumerable.Range(0, snare.Length / 2).Max(i => Math.Abs(snare[2 * i + 1]));
        left.ShouldBeInRange(0.55f, 0.61f); // 0.4 + 0.2
        right.ShouldBeInRange(0.37f, 0.41f); // the overhead panned hard left: only the direct mic
        // The hi-hat: the default keyswitch's articulation only; not the held-key, controller-triggered or pedal-range regions.
        kit.Keys[42].ShouldHaveSingleItem().Stereo.Max(Math.Abs).ShouldBeInRange(0.27f, 0.31f);
        // Tuned an octave down: twice as long; the volumes of all headers add up (−6 + 6 dB).
        var tom = kit.Keys[45].ShouldHaveSingleItem().Stereo;
        (tom.Length / 2).ShouldBeInRange(44000, 48002); // 0.5 s at half speed is 1 s
        tom.Max(Math.Abs).ShouldBeInRange(0.45f, 0.51f);
    }

    [Fact]
    public void Note_names_follow_the_sfz_convention()
    {
        SfzKit.Note("c4").ShouldBe(60);
        SfzKit.Note("c#4").ShouldBe(61);
        SfzKit.Note("db4").ShouldBe(61);
        SfzKit.Note("d2").ShouldBe(38);
        SfzKit.Note("36").ShouldBe(36);
        SfzKit.Note("h4").ShouldBeNull();
    }

    [Fact]
    public void A_file_without_drum_sounds_says_so()
    {
        Wav("pad.wav", 0.5f);
        var path = Kit("<region> key=90 sample=samples/pad.wav");
        Should.Throw<InvalidDataException>(() => SfzKit.Load(path, Rate, [36, 38], TestContext.Current.CancellationToken))
            .Message.ShouldContain("no drum sounds");
    }

    [Fact]
    public void The_songs_drums_play_at_their_song_frames_and_follow_a_seek()
    {
        var sounds = new KitSounds(Rate, new Dictionary<int, KitLayer[]> { [38] = [new KitLayer(127, Enumerable.Repeat(0.5f, 2000).ToArray())] },
            VelocityCurve.Squared);
        var track = new KitTrack { Sounds = sounds };
        track.Load([new KitHit(300, 38, 127), new KitHit(1000, 38, 127)]);
        float[] Mix(long streamFrame, long songFrame, bool playing = true)
        {
            var buffer = new float[Block * 2];
            track.Mix(buffer, new MixBlock(streamFrame, songFrame, playing, Block, Rate, new TempoMap(120)));
            return buffer;
        }
        int First(float[] b) => Array.FindIndex(b, s => s != 0) / 2;

        Mix(0, 0).ShouldAllBe(s => s == 0);
        Mix(128, 128).ShouldAllBe(s => s == 0);
        First(Mix(256, 256)).ShouldBe(300 - 256); // song frame 300
        // A seek past the second hit to song frame 990: it plays 10 frames into the block.
        Mix(384, 990).Count(s => s != 0).ShouldBeGreaterThan(0);
        // Stopped: what rings goes on, nothing new starts.
        track.Load([new KitHit(5000, 38, 127)]);
        Mix(512, 5000, playing: false).ShouldAllBe(s => s == 0); // the new song clears the voices; stopped = no new hits
    }
}
