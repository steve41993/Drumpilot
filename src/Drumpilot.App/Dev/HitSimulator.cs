#if DEBUG
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Dev;

/// <summary>
/// A simulated player for the dev tools (#91): while the play view plays, it sends each note of the song as a kit hit through the
/// MIDI service, stamped with the exact time it should be heard at (audio clock), so judging can be checked without a kit or
/// precise timing. The pattern cycles over the notes: a number is an offset in ms (negative = early), "miss" leaves the note out,
/// "wrong" hits another pad instead.
/// </summary>
internal static class HitSimulator
{
    private const double LookAheadMs = 40;
    private static int _run;

    /// <param name="bars">Played bars to hit, e.g. "1" or "2-3" (1-based); null = all from the current position.</param>
    /// <param name="offsets">Fixed offsets per instrument that replace the pattern's, e.g. "snare=+12,kick=-5".</param>
    public static string Start(PlayPageViewModel play, MidiService midi, string pattern, string? bars = null, string? offsets = null)
    {
        if (play.Song is null || play.Timeline is not { } timeline || !play.IsPlaying)
            throw new InvalidOperationException("Start playback in the play view first (e.g. run_command play.toggle).");
        var steps = pattern.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (steps.Length == 0)
            steps = ["0"];
        foreach (var s in steps)
            if (!IsStep(s))
                throw new ArgumentException($"Unknown pattern step '{s}'. Use offsets in ms (optionally @velocity, e.g. 0@110), 'miss' or 'wrong'.");
        var fixedOffsets = ParseOffsets(offsets);
        var run = ++_run;
        var audio = play.Audio;
        var factor = audio.TempoFactor;
        var tempoMap = Math.Abs(factor - 1) < 1e-9 ? timeline.TempoMap : timeline.TempoMap.Scaled(factor);
        var from = audio.HeardTick();
        var (first, last) = ParseBars(bars, timeline.Measures.Count);
        var (barFrom, barUntil) = (timeline.Measures[first].StartTick, last + 1 < timeline.Measures.Count ? timeline.Measures[last + 1].StartTick : long.MaxValue);
        if (play.PlayingLoop is { Seamless: true } loop)
            return StartLoop(play, midi, steps, fixedOffsets, loop, from, run);
        if (play.PlayingLoop is { } countedLoop)
            return StartCountedLoop(play, midi, steps, fixedOffsets, countedLoop, from, run);
        var notes = timeline.Notes().Where(n => n.Tick >= from && n.Tick >= barFrom && n.Tick < barUntil).ToList();
        _ = Task.Run(async () =>
        {
            var i = 0;
            while (run == _run && audio.IsPlaying && i < notes.Count)
            {
                var now = audio.HitMs(System.Diagnostics.Stopwatch.GetTimestamp(), midi.InputLatencyMs, midi.Latency.FineTuneMs) ?? double.MinValue;
                for (; i < notes.Count && tempoMap.ToSeconds(notes[i].Tick) * 1000 <= now + LookAheadMs; i++)
                {
                    var noteMs = tempoMap.ToSeconds(notes[i].Tick) * 1000;
                    Send(midi, steps[i % steps.Length], fixedOffsets, notes[i].Note, offset => audio.QpcForHitMs(noteMs + offset, midi.InputLatencyMs, midi.Latency.FineTuneMs));
                }
                await Task.Delay(5);
            }
        });
        return $"{notes.Count} notes from tick {from:0}, pattern {string.Join(',', steps)}";
    }

    /// <summary>
    /// A seamless loop (#41): hits its notes round after round until playback stops, at the tempo of the moment (the tempo trainer
    /// changes it between rounds). Each hit is stamped from the song time now and the distance to the note's next turn (in this
    /// round or, near the loop end, the next one), so the transport's jumps back and tempo changes need no bookkeeping. The pattern
    /// counts on over the rounds from the loop's first note: a pattern as long as a round sets each of its notes (e.g. "miss" as the
    /// last step misses the last note of every round), one as long as three rounds can play two clean rounds and a third that misses
    /// its last note (#130).
    /// </summary>
    private static string StartLoop(PlayPageViewModel play, MidiService midi, string[] steps, Dictionary<DrumInstrument, double> fixedOffsets,
        LoopRange loop, double from, int run)
    {
        var timeline = play.Timeline!;
        var audio = play.Audio;
        var notes = timeline.Notes().Where(n => n.Tick >= loop.FromTick && n.Tick < loop.UntilTick).ToList();
        var j = notes.FindIndex(n => n.Tick >= from); // the first round starts where the transport is
        _ = Task.Run(async () =>
        {
            var round = 0;
            if (j < 0)
                (j, round) = (0, 1);
            while (run == _run && audio.IsPlaying && notes.Count > 0)
            {
                var tempoMap = TempoMapOf(timeline, audio.TempoFactor);
                var loopMs = (tempoMap.ToSeconds(loop.UntilTick) - tempoMap.ToSeconds(loop.FromTick)) * 1000;
                var qpcNow = System.Diagnostics.Stopwatch.GetTimestamp();
                if (audio.HitMs(qpcNow, midi.InputLatencyMs, midi.Latency.FineTuneMs) is { } now)
                    while (true)
                    {
                        var untilNote = tempoMap.ToSeconds(notes[j].Tick) * 1000 - now;
                        if (untilNote < -SlackMs)
                            untilNote += loopMs; // its turn in the next round
                        if (untilNote > LookAheadMs)
                            break;
                        Send(midi, steps[(round * notes.Count + j) % steps.Length], fixedOffsets, notes[j].Note, offset => At(qpcNow, untilNote + offset));
                        if (++j == notes.Count)
                        {
                            if (!audio.IsLooping)
                                return; // the loop ended (a Perform run's last round, #56): no next round
                            (j, round) = (0, round + 1);
                        }
                    }
                await Task.Delay(5);
            }
        });
        return $"{notes.Count} notes per loop round (bars from tick {loop.FromTick} to {loop.UntilTick}), round after round, pattern {string.Join(',', steps)}";
    }

    /// <summary>
    /// A loop with a count-in before every round (#41): each round is a playback of its own; the notes of each are hit while it plays,
    /// the pattern counting on over the rounds as in <see cref="StartLoop"/>.
    /// </summary>
    private static string StartCountedLoop(PlayPageViewModel play, MidiService midi, string[] steps, Dictionary<DrumInstrument, double> fixedOffsets,
        LoopRange loop, double from, int run)
    {
        var timeline = play.Timeline!;
        var audio = play.Audio;
        var notes = timeline.Notes().Where(n => n.Tick >= loop.FromTick && n.Tick < loop.UntilTick).ToList();
        _ = Task.Run(async () =>
        {
            var round = 0;
            var j = Math.Max(0, notes.FindIndex(n => n.Tick >= from));
            var lastTick = double.NegativeInfinity;
            while (run == _run && play.IsPlaying && notes.Count > 0)
            {
                // The round ended (stopped, or the next playback starts again before the loop): the next one comes after its count-in.
                // Ticks, not ms: a tempo change (the trainer) moves the song time in ms but not the position.
                var tick = audio.HeardTick();
                if (j > 0 && (!audio.IsPlaying || tick < lastTick - (loop.UntilTick - loop.FromTick) / 2))
                    (j, round) = (0, round + 1);
                lastTick = tick;
                var qpcNow = System.Diagnostics.Stopwatch.GetTimestamp();
                if (audio.IsPlaying && j < notes.Count && audio.HitMs(qpcNow, midi.InputLatencyMs, midi.Latency.FineTuneMs) is { } now)
                {
                    var tempoMap = TempoMapOf(timeline, audio.TempoFactor);
                    for (; j < notes.Count; j++)
                    {
                        var untilNote = tempoMap.ToSeconds(notes[j].Tick) * 1000 - now;
                        if (untilNote > LookAheadMs)
                            break;
                        Send(midi, steps[(round * notes.Count + j) % steps.Length], fixedOffsets, notes[j].Note, offset => At(qpcNow, untilNote + offset));
                    }
                }
                await Task.Delay(5);
            }
        });
        return $"{notes.Count} notes per loop round (bars from tick {loop.FromTick} to {loop.UntilTick}), a count-in before every round, pattern {string.Join(',', steps)}";
    }

    // A note this far behind the song time is not late but due in the next round (more than any poll delay, less than a round).
    private const double SlackMs = 150;

    private static TempoMap TempoMapOf(Timeline timeline, double factor) => Math.Abs(factor - 1) < 1e-9 ? timeline.TempoMap : timeline.TempoMap.Scaled(factor);

    // The QPC time ms after qpcNow.
    private static long At(long qpcNow, double ms) => qpcNow + (long)Math.Round(ms / 1000 * System.Diagnostics.Stopwatch.Frequency);

    // A step: "miss", "wrong", or an offset in ms with an optional velocity ("-20", "0@110"; #49 uses the velocity for dynamics) and
    // extra hits on the same pad at offsets from the note ("0&-35": a flam's grace note, "0&80&160": buzz strokes, #50).
    private static bool IsStep(string s) => s is "miss" or "wrong" || Parse(s) is not null;

    private static (double Offset, int Velocity, double[] Extra)? Parse(string s)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var hits = s.Split('&');
        var extra = new double[hits.Length - 1];
        for (var i = 1; i < hits.Length; i++)
            if (!double.TryParse(hits[i], inv, out extra[i - 1]))
                return null;
        var parts = hits[0].Split('@');
        if (parts.Length > 2 || !double.TryParse(parts[0], inv, out var offset))
            return null;
        if (parts.Length == 1)
            return (offset, 100, extra);
        return int.TryParse(parts[1], inv, out var velocity) && velocity is >= 1 and <= 127 ? (offset, velocity, extra) : null;
    }

    // One step of the pattern on one note: nothing (miss), the note's pad or another one (wrong), stamped at qpcAt(offset ms).
    private static void Send(MidiService midi, string step, Dictionary<DrumInstrument, double> fixedOffsets, Note note, Func<double, long?> qpcAt)
    {
        if (step == "miss")
            return;
        var (offset, velocity, extra) = step == "wrong" ? (0, 100, Array.Empty<double>()) : Parse(step)!.Value;
        if (fixedOffsets.TryGetValue(note.Instrument, out var fixedOffset))
            offset = fixedOffset;
        var instrument = step == "wrong" ? Other(note.Instrument) : note.Instrument;
        if (NoteOf(midi.Profile, instrument, note.Zone) is not { } number)
            return;
        // In time order, as a kit sends them: grace notes before the main hit, buzz strokes after it. The extra hits are softer.
        foreach (var (at, main) in extra.Select(e => (e, false)).Append((offset, true)).OrderBy(h => h.Item1))
            if (qpcAt(at) is { } qpc)
                midi.Inject(MidiMessage.NoteOnMessage(number, main ? velocity : Math.Max(1, velocity / 2), qpc));
    }


    private static (int First, int Last) ParseBars(string? bars, int count)
    {
        if (string.IsNullOrWhiteSpace(bars))
            return (0, count - 1);
        var parts = bars.Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], out var first) || !int.TryParse(parts[^1], out var last) || first < 1 || last < first || last > count)
            throw new ArgumentException($"Bars '{bars}': use e.g. '1' or '2-3' within 1–{count}.");
        return (first - 1, last - 1);
    }

    private static Dictionary<DrumInstrument, double> ParseOffsets(string? offsets)
    {
        var result = new Dictionary<DrumInstrument, double>();
        foreach (var part in (offsets ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', StringSplitOptions.TrimEntries);
            if (kv.Length != 2 || !Enum.TryParse<DrumInstrument>(kv[0], ignoreCase: true, out var instrument)
                || !double.TryParse(kv[1], System.Globalization.CultureInfo.InvariantCulture, out var ms))
                throw new ArgumentException($"Offset '{part}': use instrument=ms, e.g. snare=+12 (instruments: {string.Join(", ", Enum.GetNames<DrumInstrument>())}).");
            result[instrument] = ms;
        }
        return result;
    }

    /// <summary>
    /// Replays a recorded capture (testdata/public/midi-captures/*.csv: port, arrival_ms, api_ms, status, data1, data2) into the
    /// MIDI service with its original spacing, starting now; MIDI clock and active sensing are skipped.
    /// </summary>
    public static string Replay(MidiService midi, string path, double speed = 1)
    {
        var rows = File.ReadLines(path).Skip(1).Select(l => l.Split(',')).Where(c => c.Length >= 6)
            .Select(c => (Ms: double.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture),
                Status: Convert.ToByte(c[3], 16), Data1: byte.Parse(c[4], System.Globalization.CultureInfo.InvariantCulture), Data2: byte.Parse(c[5], System.Globalization.CultureInfo.InvariantCulture)))
            .Where(r => r.Status < 0xF0).ToList();
        if (rows.Count == 0)
            return "No note or controller messages in the capture.";
        var run = ++_run;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var first = rows[0].Ms;
        _ = Task.Run(async () =>
        {
            foreach (var r in rows)
            {
                var at = start + (long)((r.Ms - first) / speed / 1000 * System.Diagnostics.Stopwatch.Frequency);
                while (run == _run && System.Diagnostics.Stopwatch.GetTimestamp() < at)
                    await Task.Delay(1);
                if (run != _run)
                    return;
                midi.Inject(new MidiMessage(at, r.Status, r.Data1, r.Data2));
            }
        });
        return $"Replaying {rows.Count} messages over {(rows[^1].Ms - first) / speed / 1000:0.0} s";
    }

    // A pad of another group, so lenient judging counts it as wrong.
    private static DrumInstrument Other(DrumInstrument instrument) => instrument == DrumInstrument.Ride ? DrumInstrument.Tom1 : DrumInstrument.Ride;

    private static int? NoteOf(MappingProfile profile, DrumInstrument instrument, Zone zone)
    {
        var pads = profile.Pads.Where(p => p.Pad.Instrument == instrument && p.Notes.Count > 0).ToList();
        if (pads.Count == 0 && instrument == DrumInstrument.Kick2)
            return NoteOf(profile, DrumInstrument.Kick, zone); // a double pedal on the one kick trigger
        return (pads.FirstOrDefault(p => p.Pad.Zone == zone) ?? pads.FirstOrDefault())?.Notes[0];
    }
}
#endif
