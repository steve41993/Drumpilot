using Drumpilot.Core.Music;
using AtBar = AlphaTab.Model.Bar;
using AtBeat = AlphaTab.Model.Beat;
using AtNote = AlphaTab.Model.Note;
using AtVoice = AlphaTab.Model.Voice;
using CoreNote = Drumpilot.Core.Music.Note;
using Direction = AlphaTab.Model.Direction;
using Duration = AlphaTab.Model.Duration;

namespace Drumpilot.Notation;

/// <summary>Identifies the Core note behind a drawn alphaTab note.</summary>
public sealed record NoteRef(int MeasureIndex, CoreNote Note);

/// <summary>
/// Converts the onset-based Core model into an alphaTab score: hands and feet share one voice with all stems up (drum-book
/// style, saves the space below the staff; #94),
/// durations are derived from the onsets beat by beat (a note lasts until the next onset, then rests fill the beat),
/// and beats whose onsets only fit a triplet grid are written as triplets.
/// </summary>
public static class ScoreConverter
{
    private const long SixtyFourth = Ticks.PerQuarter / 16; // binary grid (#80: 64th runs, e.g. a rimshot roll a 64th late)
    private const long TripletSixteenth = Ticks.PerQuarter / 6; // triplet grid

    private static readonly (long Ticks, Duration Duration)[] Values =
    [
        (3840, Duration.Whole), (1920, Duration.Half), (960, Duration.Quarter), (480, Duration.Eighth),
        (240, Duration.Sixteenth), (120, Duration.ThirtySecond), (60, Duration.SixtyFourth),
    ];

    public sealed record Result(AlphaTab.Model.Score Score, IReadOnlyDictionary<AtNote, NoteRef> Notes);

    /// <param name="rowsAbove">Text rows per measure that Drumpilot draws above the staff (#92). They are reserved with an invisible
    /// beat text, so alphaTab puts its section and tempo texts above them.</param>
    /// <param name="export">For a file (#80): accents and sticking go into the score itself (on screen Drumpilot draws them).</param>
    public static Result Convert(Song song, DrumKitLayout kit, AlphaTab.Settings settings, IReadOnlyList<int>? rowsAbove = null, bool export = false)
    {
        lock (NotationRenderer.AlphaTabSync)
            return ConvertLocked(song, kit, settings, rowsAbove, export);
    }

    private static Result ConvertLocked(Song song, DrumKitLayout kit, AlphaTab.Settings settings, IReadOnlyList<int>? rowsAbove, bool export)
    {
        // Score.Tempo is derived from the first tempo automation (added to master bar 0).
        var score = new AlphaTab.Model.Score { Title = song.Metadata.Title, Artist = song.Metadata.Artist ?? "" };
        // The default second copyright line is a "rendered by alphaTab" footer; our UI shows its own header.
        score.Style = new AlphaTab.Model.ScoreStyle();
        foreach (var element in new[] { AlphaTab.Model.ScoreSubElement.Copyright, AlphaTab.Model.ScoreSubElement.CopyrightSecondLine })
            score.Style.HeaderAndFooter.Set(element, new AlphaTab.Model.HeaderFooterStyle("", false, AlphaTab.Platform.TextAlign.Center));
        var track = new AlphaTab.Model.Track { Name = "Drums", ShortName = "Dr." };
        track.PlaybackInfo.PrimaryChannel = 9;
        track.PlaybackInfo.SecondaryChannel = 9;
        foreach (var articulation in kit.ToAlphaTab())
            track.PercussionArticulations.Add(articulation);
        var staff = new AlphaTab.Model.Staff { ShowTablature = false, ShowStandardNotation = true };
        staff.IsPercussion = true;
        track.AddStaff(staff);
        score.AddTrack(track);

        var notes = new Dictionary<AtNote, NoteRef>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < song.Measures.Count; i++)
        {
            var measure = song.Measures[i];
            score.AddMasterBar(MasterBar(song, i));
            var bar = new AtBar { Clef = AlphaTab.Model.Clef.Neutral };
            staff.AddBar(bar);

            bar.AddVoice(BuildVoice(measure.Notes.ToList(), measure.TimeSignature, i, kit, notes, rowsAbove?[i] ?? 0, export));
        }

        score.Finish(settings);
        return new Result(score, notes);
    }

    private static AlphaTab.Model.MasterBar MasterBar(Song song, int index)
    {
        var m = song.Measures[index];
        var mb = new AlphaTab.Model.MasterBar
        {
            TimeSignatureNumerator = m.TimeSignature.Numerator,
            TimeSignatureDenominator = m.TimeSignature.Denominator,
            IsRepeatStart = m.RepeatStart,
            RepeatCount = m.RepeatCount,
            AlternateEndings = m.Volta?.Aggregate(0, (mask, pass) => mask | (1 << (pass - 1))) ?? 0,
        };

        if (index == 0)
            mb.TempoAutomations.Add(AlphaTab.Model.Automation.BuildTempoAutomation(false, 0, song.InitialTempoBpm, 2, true));
        foreach (var t in m.TempoMarks)
            mb.TempoAutomations.Add(AlphaTab.Model.Automation.BuildTempoAutomation(false, (double)t.Offset / m.Length, t.Bpm, 2, true));

        if (song.Sections.FirstOrDefault(s => s.FirstMeasure == index) is { } section)
            mb.Section = new AlphaTab.Model.Section { Text = section.Name, Marker = "" };

        foreach (var direction in Directions(m))
            mb.AddDirection(direction);
        return mb;
    }

    private static IEnumerable<Direction> Directions(Measure m)
    {
        switch (m.Marker)
        {
            case Marker.Segno: yield return Direction.TargetSegno; break;
            case Marker.Coda: yield return Direction.TargetCoda; break;
            case Marker.Fine: yield return Direction.TargetFine; break;
        }
        switch (m.Jump)
        {
            case Jump.DaCapo: yield return Direction.JumpDaCapo; break;
            case Jump.DaCapoAlFine: yield return Direction.JumpDaCapoAlFine; break;
            case Jump.DaCapoAlCoda: yield return Direction.JumpDaCapoAlCoda; break;
            case Jump.DalSegno: yield return Direction.JumpDalSegno; break;
            case Jump.DalSegnoAlFine: yield return Direction.JumpDalSegnoAlFine; break;
            case Jump.DalSegnoAlCoda: yield return Direction.JumpDalSegnoAlCoda; break;
            case Jump.ToCoda: yield return Direction.JumpDaCoda; break;
        }
    }

    private static AtVoice BuildVoice(List<CoreNote> notes, TimeSignature signature, int measureIndex, DrumKitLayout kit,
        Dictionary<AtNote, NoteRef> map, int rowsAbove, bool export = false)
    {
        var voice = new AtVoice();

        foreach (var (written, isNote, tuplet, chord) in Events(notes, signature))
        {
            // Drum notation: stems always up, whatever the pitch rules of alphaTab would choose.
            var beat = new AtBeat
            {
                Duration = written.Duration,
                Dots = written.Dots,
                PreferredBeamDirection = AlphaTab.Rendering.Utils.BeamDirection.Up,
            };
            if (tuplet)
            {
                beat.TupletNumerator = 3;
                beat.TupletDenominator = 2;
            }
            if (isNote)
            {
                foreach (var grace in GraceBeats(chord, kit))
                    voice.AddBeat(grace);
                foreach (var n in chord)
                {
                    var atNote = new AtNote
                    {
                        PercussionArticulation = kit.ArticulationIndex(n),
                        IsGhost = n.Dynamic == Dynamic.Ghost,
                        // Accents are drawn by Drumpilot beyond the stems (#93); alphaTab would put them on the notehead side.
                        Accentuated = export && n.Dynamic == Dynamic.Accent ? AlphaTab.Model.AccentuationType.Normal : AlphaTab.Model.AccentuationType.None,
                    };
                    beat.AddNote(atNote);
                    map[atNote] = new NoteRef(measureIndex, n);
                }
                // Sticking in a file: the letters Drumpilot draws under the beat ("R", "L", or "RL"), as the beat's text.
                if (export && StickingText(chord) is { Length: > 0 } sticking)
                    beat.Text = sticking;
                if (chord.Any(n => n.Articulation.HasFlag(Articulation.Buzz)))
                    beat.TremoloPicking = new AlphaTab.Model.TremoloPickingEffect { Style = AlphaTab.Model.TremoloPickingStyle.BuzzRoll, Marks = 3 };
            }
            voice.AddBeat(beat);
        }
        // The first beat carries the section and tempo texts, which share the beat's effect colour, so a later beat reserves the rows.
        if (rowsAbove > 0 && voice.Beats.Count > 1)
            ReserveTextRows(voice.Beats[^1], rowsAbove);
        return voice;
    }

    /// <summary>The sticking of a chord as drawn: "R", "L", "RL", or empty.</summary>
    public static string StickingText(IEnumerable<CoreNote> chord) =>
        string.Concat(chord.Select(n => n.Sticking).Where(s => s != Sticking.None).Distinct().Order().Select(s => s == Sticking.Right ? "R" : "L"));

    private static void ReserveTextRows(AtBeat beat, int rows)
    {
        // alphaTab ignores whitespace, so the reserving text is real letters, drawn transparent.
        beat.Text = string.Join('\n', Enumerable.Repeat("RL", rows));
        beat.Style ??= new AlphaTab.Model.BeatStyle();
        beat.Style.Colors.Set(AlphaTab.Model.BeatSubElement.Effects, Transparent);
    }

    /// <summary>Flam = one slashed grace note, drag = two grace 16ths, both on the instruments that carry the ornament.</summary>
    private static IEnumerable<AtBeat> GraceBeats(IReadOnlyList<CoreNote> chord, DrumKitLayout kit)
    {
        var flams = chord.Where(n => n.Articulation.HasFlag(Articulation.Flam)).ToList();
        var drags = chord.Where(n => n.Articulation.HasFlag(Articulation.Drag)).ToList();
        if (flams.Count > 0)
            yield return Grace(flams, Duration.Eighth, kit, slashed: true);
        if (drags.Count > 0)
            for (var i = 0; i < 2; i++)
                yield return Grace(drags, Duration.Sixteenth, kit, slashed: false);
    }

    private static AtBeat Grace(IEnumerable<CoreNote> notes, Duration duration, DrumKitLayout kit, bool slashed)
    {
        var beat = new AtBeat { Duration = duration, GraceType = AlphaTab.Model.GraceType.BeforeBeat, Slashed = slashed };
        foreach (var n in notes)
            beat.AddNote(new AtNote { PercussionArticulation = kit.ArticulationIndex(n with { Articulation = Articulation.None, Dynamic = Dynamic.Normal }) });
        return beat;
    }

    private static readonly AlphaTab.Model.Color Transparent = new(0, 0, 0, 0);

    internal readonly record struct Written(Duration Duration, int Dots, long Ticks);

    /// <summary>Beats of one voice in order: (written value, is note, is triplet, chord notes).</summary>
    internal static IEnumerable<(Written Value, bool IsNote, bool Tuplet, IReadOnlyList<CoreNote> Chord)> Events(
        IReadOnlyList<CoreNote> notes, TimeSignature signature)
    {
        var beatLength = signature.TicksPerBeat;
        var length = signature.TicksPerMeasure;
        var onsets = notes.GroupBy(n => Snap(n.Offset, notes, signature)).OrderBy(g => g.Key).ToList();

        for (long beatStart = 0; beatStart < length; beatStart += beatLength)
        {
            var beatEnd = Math.Min(beatStart + beatLength, length);
            var inBeat = onsets.Where(g => g.Key >= beatStart && g.Key < beatEnd).ToList();
            var triplet = beatLength == Ticks.PerQuarter && inBeat.Any(g => (g.Key - beatStart) % SixtyFourth != 0);
            // Triplets are written 1.5× longer (3 in the time of 2).
            long ToWritten(long t) => triplet ? t * 3 / 2 : t;

            var position = beatStart;
            foreach (var (start, chord) in inBeat.Select(g => (g.Key, (IReadOnlyList<CoreNote>)g.ToList())).Prepend((beatStart, [])))
            {
                if (start > position)
                    foreach (var rest in Decompose(ToWritten(position - beatStart), ToWritten(start - position)))
                        yield return (rest, false, triplet, []);
                if (chord.Count == 0)
                    continue;
                var next = inBeat.Select(g => g.Key).Where(o => o > start).DefaultIfEmpty(beatEnd).First();
                var pieces = Decompose(ToWritten(start - beatStart), ToWritten(next - start)).ToList();
                yield return (pieces[0], true, triplet, chord);
                foreach (var rest in pieces.Skip(1))
                    yield return (rest, false, triplet, []);
                position = next;
            }
            if (position < beatEnd && inBeat.Count == 0)
                foreach (var rest in Decompose(0, ToWritten(beatEnd - beatStart)))
                    yield return (rest, false, false, []);
            else if (position < beatEnd)
                foreach (var rest in Decompose(ToWritten(position - beatStart), ToWritten(beatEnd - position)))
                    yield return (rest, false, triplet, []);
        }
    }

    /// <summary>Splits a span into note values aligned to their own length; dotted only when it starts on a double-length boundary.</summary>
    internal static IEnumerable<Written> Decompose(long start, long length)
    {
        while (length > 0)
        {
            var (ticks, duration) = Values.FirstOrDefault(v => v.Ticks <= length && start % v.Ticks == 0);
            if (ticks == 0)
            {
                (ticks, duration) = Values[^1]; // unaligned remainder: smallest value
            }
            var dotted = ticks * 3 / 2;
            if (dotted <= length && start % (ticks * 2) == 0 && ticks > Values[^1].Ticks)
            {
                yield return new Written(duration, 1, dotted);
                start += dotted;
                length -= dotted;
            }
            else
            {
                yield return new Written(duration, 0, ticks);
                start += ticks;
                length -= ticks;
            }
        }
    }

    /// <summary>
    /// Snaps an offset onto what the notation (and so a Guitar Pro export) can write, for display only. A note on the binary (1/64)
    /// or the triplet (1/16T) grid stays where it is. A note on neither goes to the triplet grid when its beat has a note only on that
    /// grid, else to the binary one: snapped into the grid its beat is written in, it does not throw the other notes of the beat off.
    /// </summary>
    private static long Snap(long offset, IReadOnlyList<CoreNote> notes, TimeSignature signature)
    {
        var beatLength = signature.TicksPerBeat;
        var beatStart = offset / beatLength * beatLength;
        static bool OnGrid(long relative) => relative % SixtyFourth == 0 || relative % TripletSixteenth == 0;
        if (OnGrid(offset - beatStart))
            return offset;
        var triplet = beatLength == Ticks.PerQuarter && notes.Any(n =>
            n.Offset >= beatStart && n.Offset < beatStart + beatLength && (n.Offset - beatStart) % SixtyFourth != 0 && (n.Offset - beatStart) % TripletSixteenth == 0);
        var step = triplet ? TripletSixteenth : SixtyFourth;
        var snapped = beatStart + (long)Math.Round((double)(offset - beatStart) / step) * step;
        return Math.Min(snapped, signature.TicksPerMeasure - step);
    }
}
