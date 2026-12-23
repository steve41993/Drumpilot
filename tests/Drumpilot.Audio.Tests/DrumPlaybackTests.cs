using Drumpilot.Audio;
using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.Audio.Tests;

public sealed class DrumPlaybackTests : IDisposable
{
    private const int Rate = 48000;
    private const int Block = 128;
    private const long Beat = Rate / 2; // 120 bpm
    private static readonly byte[] SoundFont = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "sonivox.sf2"));

    // Two bars of snare quarters at 120 bpm.
    private static readonly Song Snare = new()
    {
        Metadata = new SongMetadata("Snare", "Test"),
        InitialTempoBpm = 120,
        Measures =
        [
            new Measure { Notes = [.. Enumerable.Range(0, 4).Select(b => new Note(b * Ticks.PerQuarter, DrumInstrument.Snare))] },
            new Measure { Notes = [.. Enumerable.Range(0, 4).Select(b => new Note(b * Ticks.PerQuarter, DrumInstrument.Snare))] },
        ],
    };

    private readonly DrumPlayback _drums = new(Rate, SoundFont);
    private readonly Timeline _timeline = new(Snare);

    public DrumPlaybackTests() => _drums.Load(Snare, _timeline, _timeline.TempoMap, DrumKitLayout.Weinberg);

    public void Dispose() => _drums.Dispose();

    [Fact]
    public void The_midi_follows_the_timeline_with_GM_keys_and_dynamics()
    {
        var hits = DrumMidi.Hits(_timeline, _timeline.TempoMap, DrumKitLayout.Weinberg).ToList();
        hits.Count.ShouldBe(8);
        hits.ShouldAllBe(h => h.Key == 38 && h.Velocity == 92); // acoustic snare, normal
        hits.Select(h => h.Tick).ShouldBe(Enumerable.Range(0, 8).Select(b => (long)b * Ticks.PerQuarter));

        var flam = new Timeline(new Song { Metadata = new SongMetadata("Flam", "Test"), Measures = [new Measure { Notes = [new Note(Ticks.PerQuarter, DrumInstrument.Snare, Dynamic: Dynamic.Accent, Articulation: Articulation.Flam)] }] });
        DrumMidi.Hits(flam, flam.TempoMap, DrumKitLayout.Weinberg).Select(h => h.Velocity).ShouldBe([45, 122]); // soft grace note, then the accent
    }

    [Fact]
    public void Playback_from_the_count_in_puts_every_hit_on_its_frame()
    {
        // Stopped at the count-in (one bar before tick 0): the drums prepare that position, then play from it.
        var start = -4 * Beat;
        WaitPrepared(start);
        var onsets = Onsets(Play(start, 6 * Beat));
        // Silent count-in, then beats 1-3. alphaSynth starts notes on its 64-frame micro-buffers (≈ 1.3 ms, spike #7: SD 1.5 ms),
        // so a hit lands within ±64 frames plus the attack detector's ±26 frames. Judging never uses synth timing.
        onsets.Count.ShouldBe(3);
        for (var i = 0; i < 3; i++)
            onsets[i].ShouldBeInRange(i * Beat - 100, i * Beat + 100);
        _drums.Underruns.ShouldBe(0);
    }

    [Fact]
    public void A_seek_while_stopped_starts_exactly_at_the_new_position()
    {
        var start = 5 * Beat - 2400; // 50 ms before beat 6
        WaitPrepared(start);
        var onsets = Onsets(Play(start, 2 * Beat));
        onsets[0].ShouldBeInRange(5 * Beat - 100, 5 * Beat + 100);
    }

    [Fact]
    public void A_looped_bar_goes_round_without_a_gap()
    {
        // Through the engine, as in the app: one beat of count-in, then bar 2 looped three times.
        var engine = new AudioEngine(Rate, timestamp: () => 0, qpcFrequency: 10_000_000);
        engine.Mixer.Add("drums", _drums);
        engine.Transport.SetTempoMap(_timeline.TempoMap);
        engine.Transport.SeekToTick(3 * Ticks.PerQuarter); // beat 4 of bar 1 as "count-in" (its snare plays too)
        engine.Transport.SetLoop(4 * Ticks.PerQuarter, 8 * Ticks.PerQuarter);
        var buffer = new float[2 * Block];
        WaitFor(() =>
        {
            engine.Read(buffer); // stopped: the drums prepare the start position
            return _drums.IsPrepared && _drums.BufferedFrames >= 64 * Block;
        }, "the drums did not prepare the start");
        engine.Transport.Play();
        var output = new Dictionary<long, float>();
        for (long frame = 0; frame < 13 * Beat; frame += Block)
        {
            WaitFor(() => _drums.BufferedFrames >= Block, $"the drums did not render frame {frame}");
            engine.Read(buffer);
            for (var i = 0; i < Block; i++)
                output[frame + i] = buffer[2 * i];
        }
        // A hit on every beat of the output: beat 4 of bar 1, then 3 rounds of 4 beats, the wrap included.
        var onsets = Onsets(output).Where(o => o < 13 * Beat - 100).ToList(); // the last block runs a few frames past
        onsets.Count.ShouldBe(13, string.Join(", ", onsets));
        for (var i = 0; i < 13; i++)
            onsets[i].ShouldBeInRange(i * Beat - 100, i * Beat + 100);
        _drums.Underruns.ShouldBe(0);
    }

    [Fact]
    public void Playing_from_elsewhere_than_the_stopped_position_starts_there()
    {
        // The band's case: prepared where playback last stopped (here the start of bar 2), then Play from the count-in in front of
        // bar 1 without a stopped block in between (the transport seeks and plays at once), and nothing forces a new segment as
        // SetSilentUntil does for the drums. Every beat must sound, not only those from where it had stopped.
        WaitPrepared(4 * Beat);
        var onsets = Onsets(Play(-4 * Beat, 9 * Beat + Beat / 2)); // the count-in, then bar 1 and the first two beats of bar 2
        onsets.Count.ShouldBe(6, string.Join(", ", onsets));
        for (var i = 0; i < 6; i++)
            onsets[i].ShouldBeInRange(i * Beat - 100, i * Beat + 100);
    }

    [Fact]
    public void A_second_synth_plays_the_band_of_an_imported_song()
    {
        // #62: the piano of drums-and-piano.musicxml (a whole note C, then G) on the drums' timeline.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Drumpilot.slnx")))
            root = root.Parent!;
        var data = File.ReadAllBytes(Path.Combine(root.FullName, "testdata", "public", "import", "drums-and-piano.musicxml"));
        var arrangement = Notation.Import.Arrangement.Read(data, "drums-and-piano.musicxml")!;
        using var band = new DrumPlayback(Rate, SoundFont);
        band.LoadMidi(arrangement.ToMidi(_timeline, _timeline.TempoMap), _timeline.TotalTicks, _timeline.TempoMap);
        var buffer = new float[2 * Block];
        WaitFor(() =>
        {
            band.Mix(buffer, new MixBlock(0, -Beat, false, Block, Rate, _timeline.TempoMap));
            return band.IsPrepared && band.BufferedFrames >= 64 * Block;
        }, "the band did not prepare");
        var output = new List<float>();
        for (var frame = -Beat; frame < 2 * Beat; frame += Block)
        {
            WaitFor(() => band.BufferedFrames >= Block, $"the band did not render frame {frame}");
            Array.Clear(buffer);
            band.Mix(buffer, new MixBlock(0, frame, true, Block, Rate, _timeline.TempoMap));
            output.AddRange(buffer.Where((_, i) => i % 2 == 0));
        }
        output.Take((int)Beat - 200).Max(Math.Abs).ShouldBe(0f); // silent before the song starts
        output.Skip((int)Beat + 2400).Max(Math.Abs).ShouldBeGreaterThan(0.01f); // the piano sounds
        band.Underruns.ShouldBe(0);
    }

    [Fact]
    public void Another_song_after_none_does_not_play_the_previous_one()
    {
        // #233: the play view clears the band before it loads the next song's; the feeder took the new MIDI for the old one.
        using var band = new DrumPlayback(Rate, SoundFont);
        float Peak(Song song)
        {
            var timeline = new Timeline(song);
            band.LoadMidi(DrumMidi.Build(song, timeline, timeline.TempoMap, DrumKitLayout.Weinberg), timeline.TotalTicks, timeline.TempoMap);
            var buffer = new float[2 * Block];
            WaitFor(() =>
            {
                band.Mix(buffer, new MixBlock(0, 0, false, Block, Rate, timeline.TempoMap));
                return band.IsPrepared && band.BufferedFrames >= 90_000; // nearly full, soon with a spare exporter
            }, "the band did not prepare");
            Thread.Sleep(300);
            var peak = 0f;
            for (var frame = 0L; frame < Beat; frame += Block)
            {
                WaitFor(() => band.BufferedFrames >= Block, "the band fell behind");
                Array.Clear(buffer);
                band.Mix(buffer, new MixBlock(0, frame, true, Block, Rate, timeline.TempoMap));
                peak = Math.Max(peak, buffer.Max(Math.Abs));
            }
            return peak;
        }
        Peak(Snare).ShouldBeGreaterThan(0.01f);
        band.LoadMidi(null, 0, null);
        Peak(Snare with { Measures = [new Measure(), new Measure()] }).ShouldBe(0f); // an empty song is silent
    }

    // #125: waits until the feeder has rendered what the next blocks need, instead of sleeping a fixed time (which a loaded
    // machine, e.g. all test projects running at once, can outrun). The time limit only catches a hang.
    private static void WaitFor(Func<bool> ready, string what)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30), what);
            Thread.Sleep(1);
        }
    }

    // Stopped at frame: the drums prepare that position (the request is made by mixing), then play from it at once.
    private void WaitPrepared(long frame)
    {
        var buffer = new float[2 * Block];
        WaitFor(() =>
        {
            _drums.Mix(buffer, new MixBlock(0, frame, false, Block, Rate, _timeline.TempoMap));
            return _drums.IsPrepared && _drums.BufferedFrames >= 64 * Block;
        }, $"the drums did not prepare frame {frame}");
    }

    // Plays from frame for the given length and returns the left channel, indexed by song frame relative to tick 0. Each block is
    // mixed once the feeder has rendered it, as a device's buffers come only as fast as real time.
    private Dictionary<long, float> Play(long from, long length)
    {
        var result = new Dictionary<long, float>();
        var buffer = new float[2 * Block];
        for (var frame = from; frame < from + length; frame += Block)
        {
            WaitFor(() => _drums.BufferedFrames >= Block, $"the drums did not render frame {frame}");
            Array.Clear(buffer);
            _drums.Mix(buffer, new MixBlock(0, frame, true, Block, Rate, _timeline.TempoMap));
            if (!_drums.IsPrepared)
                Thread.Sleep(3); // a jump: the ring still holds the old position; at a device's pace, or the feeder never catches up
            for (var i = 0; i < Block; i++)
                result[frame + i] = buffer[2 * i];
        }
        return result;
    }

    // Frames where the level rises above a threshold after at least 50 ms of quiet.
    private static List<long> Onsets(Dictionary<long, float> samples)
    {
        var onsets = new List<long>();
        var lastLoud = long.MinValue / 2; // far before, without overflowing the difference below
        foreach (var (frame, value) in samples.OrderBy(kv => kv.Key))
        {
            if (Math.Abs(value) < 0.02)
                continue;
            if (frame - lastLoud > Rate / 20 && (onsets.Count == 0 || frame - onsets[^1] > Rate / 5))
                onsets.Add(frame);
            lastLoud = frame;
        }
        return onsets;
    }
}
