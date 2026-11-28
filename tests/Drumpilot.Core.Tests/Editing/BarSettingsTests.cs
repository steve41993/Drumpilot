using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Editing;

/// <summary>#15: grid per beat, time signature, tempo and sections.</summary>
public class BarSettingsTests
{
    private const long Q = Ticks.PerQuarter;
    private const long T = Q / 3;

    private static string Labels(IEnumerable<GridStep> steps) => string.Join(" ", steps.Select(s => s.Label));

    [Fact]
    public void Each_beat_is_straight_or_triplet()
    {
        var empty = new Measure();
        Labels(StepGrid.Steps(empty, GridResolution.Eighth)).ShouldBe("1 & 2 & 3 & 4 &");
        Labels(StepGrid.Steps(empty, GridResolution.Eighth, triplets: true)).ShouldBe("1 trip let 2 trip let 3 trip let 4 trip let");
        StepGrid.Steps(empty, GridResolution.Sixteenth, triplets: true).Count.ShouldBe(24); // sixteenth triplets
        StepGrid.Steps(empty, GridResolution.ThirtySecond, triplets: true).Count.ShouldBe(48);
        StepGrid.Steps(empty, GridResolution.ThirtySecond).Count.ShouldBe(32);

        // Beat 2 toggled: one triplet beat between straight sixteenths.
        var mixed = StepGrid.Steps(empty, GridResolution.Eighth, toggledBeats: new HashSet<int> { 1 });
        Labels(mixed).ShouldBe("1 & 2 trip let 3 & 4 &");
        mixed.Where(s => s.Beat == 1).Select(s => s.Offset).ShouldBe([Q, Q + T, Q + 2 * T]);
    }

    [Fact]
    public void A_beat_follows_its_notes_so_none_becomes_invisible()
    {
        var measure = new Measure { Notes = [new Note(Q + T, DrumInstrument.Snare), new Note(2 * Q + Q / 4, DrumInstrument.Snare)] };
        var steps = StepGrid.Steps(measure, GridResolution.Sixteenth);
        steps.Where(s => s.Beat == 1).ShouldAllBe(s => s.IsTriplet);
        // An explicit switch wins: the notes that do not fit show as dots in the cells.
        var switched = StepGrid.Steps(measure, GridResolution.Sixteenth, toggledBeats: new HashSet<int> { 1, 2 });
        switched.Where(s => s.Beat == 1).ShouldAllBe(s => !s.IsTriplet); // the auto triplet beat back to straight
        switched.Where(s => s.Beat == 2).ShouldAllBe(s => s.IsTriplet);
        StepGrid.Cell(measure, DrumInstrument.Snare, 2 * Q, T).HasOffGridNotes.ShouldBeTrue();
        // In x/8 a beat is an eighth: 1/16 gives two steps, triplets three.
        StepGrid.Steps(new Measure { TimeSignature = new TimeSignature(6, 8) }, GridResolution.Sixteenth, triplets: true).Count.ShouldBe(18);
    }

    private static SongEditor Editor(int bars = 4) => new(new Song
    {
        Metadata = new SongMetadata("t"),
        InitialTempoBpm = 100,
        Measures = [.. Enumerable.Range(0, bars).Select(_ => SampleSongs.Groove())],
    });

    [Fact]
    public void A_time_signature_change_applies_up_to_the_next_change_and_trims_the_notes()
    {
        var editor = Editor();
        editor.GoTo(3);
        editor.SetTimeSignature(new TimeSignature(6, 8));
        editor.GoTo(1);
        editor.SetTimeSignature(new TimeSignature(3, 4));
        editor.Song.Measures.Select(m => m.TimeSignature.ToString()).ShouldBe(["4/4", "3/4", "3/4", "6/8"]);
        editor.Song.Measures[1].Notes.ShouldAllBe(n => n.Offset < 3 * Q);
        editor.Song.Validate().ShouldBeEmpty();
        editor.Undo();
        editor.Song.Measures[1].Notes.Count.ShouldBe(SampleSongs.Groove().Notes.Count);
    }

    [Fact]
    public void Tempo_is_the_initial_tempo_in_bar_one_and_a_change_elsewhere()
    {
        var editor = Editor();
        editor.SetTempo(90);
        editor.Song.InitialTempoBpm.ShouldBe(90);
        editor.GoTo(2);
        editor.TempoAtStart(2).ShouldBe(90);
        editor.SetTempo(120);
        editor.Measure.TempoMarks.ShouldBe([new TempoMark(0, 120)]);
        editor.TempoAtStart(3).ShouldBe(120);
        editor.SetTempo(90); // back to the running tempo: the change is removed
        editor.Measure.TempoMarks.ShouldBeEmpty();
    }

    [Fact]
    public void A_section_starts_at_the_bar_and_runs_to_the_next_start()
    {
        var editor = Editor(6);
        editor.SetSection("Intro");
        editor.Song.Sections.ShouldBe([new Section("Intro", 0, 5)]);
        editor.GoTo(2);
        editor.SetSection(" Verse ");
        editor.GoTo(4);
        editor.SetSection(null); // no section from bar 5 on
        editor.Song.Sections.ShouldBe([new Section("Intro", 0, 1), new Section("Verse", 2, 3)]);
        editor.SectionAt(5).ShouldBeNull();

        editor.GoTo(2);
        editor.SetSection("Intro"); // same name as the previous one: they merge
        editor.Song.Sections.ShouldBe([new Section("Intro", 0, 3)]);
        editor.Song.Validate().ShouldBeEmpty();
    }
}
