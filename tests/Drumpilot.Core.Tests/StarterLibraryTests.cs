using Drumpilot.Core.Content;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#56: the bundled courses and the grid they are written in.</summary>
public class StarterLibraryTests
{
    [Fact]
    public void A_grid_line_gives_notes_on_its_steps_with_their_symbols_and_sticking()
    {
        var bar = DrumGrid.Bar(16, "R-L- ---- ---- ----", (DrumInstrument.Snare, "X-f- g--- ---- d---"), (DrumInstrument.HiHat, "---- ---- o--- ----"),
            (DrumInstrument.Kick, "x--- ---- ---- ----"));
        bar.Notes.ShouldBe([
            new Note(0, DrumInstrument.Snare, Dynamic: Dynamic.Accent, Sticking: Sticking.Right),
            new Note(0, DrumInstrument.Kick), // feet get no sticking
            new Note(480, DrumInstrument.Snare, Articulation: Articulation.Flam, Sticking: Sticking.Left),
            new Note(960, DrumInstrument.Snare, Dynamic: Dynamic.Ghost),
            new Note(1920, DrumInstrument.HiHat, Articulation: Articulation.Open),
            new Note(2880, DrumInstrument.Snare, Articulation: Articulation.Drag),
        ], ignoreOrder: true);
        DrumGrid.Bar(12, null, (DrumInstrument.Ride, "x-- b")).Notes.Select(n => (n.Offset, n.Zone)).ShouldBe([(0L, Zone.Default), (960L, Zone.Bell)]);
    }

    [Fact]
    public void Grid_mistakes_are_caught()
    {
        Should.Throw<ArgumentException>(() => DrumGrid.Bar(7, null)); // does not divide the bar
        Should.Throw<ArgumentException>(() => DrumGrid.Bar(4, null, (DrumInstrument.Snare, "x-x-x")));
        Should.Throw<ArgumentException>(() => DrumGrid.Bar(4, null, (DrumInstrument.Snare, "x-q-")));
    }

    [Fact]
    public void The_four_agreed_courses_aim_at_their_tempo_ranges()
    {
        StarterLibrary.Courses.Select(c => c.Name).ShouldBe(["Timing Foundations", "Hand Technique 1", "Groove Basics", "Styles"]);
        (double Min, double Max)[] ranges = [(60, 100), (90, 120), (80, 120), (80, 120)];
        foreach (var (course, (min, max)) in StarterLibrary.Courses.Zip(ranges))
            course.Exercises.ShouldAllBe(e => e.BpmGoal >= min && e.BpmGoal <= max && e.Song.InitialTempoBpm == e.BpmGoal, course.Name); // written at the goal
    }

    [Fact]
    public void Every_exercise_is_valid_playable_tagged_and_survives_storage()
    {
        var exercises = StarterLibrary.Courses.SelectMany(c => c.Exercises).ToList();
        exercises.Count.ShouldBeGreaterThan(30);
        exercises.Select(e => e.Song.Metadata.Title).ShouldBeUnique();
        foreach (var song in exercises.Select(e => e.Song))
        {
            song.Validate().ShouldBeEmpty(song.Metadata.Title);
            Playability.Check(song).ShouldBeEmpty(song.Metadata.Title);
            song.Metadata.Tags.ShouldContain(StarterLibrary.Tag);
            song.Measures.ShouldAllBe(m => m.Notes.Count > 0, song.Metadata.Title);
            SongSerializer.ToJson(SongSerializer.FromJson(SongSerializer.ToJson(song))).ShouldBe(SongSerializer.ToJson(song));
        }
    }

    [Fact]
    public void Courses_and_exercises_say_what_they_train_and_what_to_look_out_for()
    {
        StarterLibrary.Courses.ShouldAllBe(c => c.Description.Contains("Look out for"));
        StarterLibrary.Courses.SelectMany(c => c.Exercises).ShouldAllBe(e => e.Song.Metadata.Description!.Contains("Look out for"));
        var json = SongSerializer.ToJson(StarterLibrary.Courses[0].Exercises[0].Song);
        SongSerializer.FromJson(json).Metadata.Description.ShouldBe(StarterLibrary.Courses[0].Exercises[0].Song.Metadata.Description);
    }

    [Fact]
    public void Double_bass_alternates_the_feet_on_the_two_kicks()
    {
        // Owner: the left foot's kick is written one step below the kick.
        var styles = StarterLibrary.Courses.Single(c => c.Name == "Styles").Exercises;
        var sixteenths = styles.Single(e => e.Song.Metadata.Title == "Double bass sixteenths").Song.Measures[0].Notes;
        string.Concat(sixteenths.Where(n => n.Instrument.Group() == InstrumentGroup.Kick).OrderBy(n => n.Offset).Select(n => n.Instrument == DrumInstrument.Kick ? 'R' : 'L'))
            .ShouldBe("RLRLRLRLRLRLRLRL");
        var gallop = styles.Single(e => e.Song.Metadata.Title == "Double bass gallop").Song.Measures[0].Notes;
        string.Concat(gallop.Where(n => n.Instrument.Group() == InstrumentGroup.Kick && n.Offset < 960).OrderBy(n => n.Offset).Select(n => n.Instrument == DrumInstrument.Kick ? 'R' : 'L'))
            .ShouldBe("RRL");
    }

    [Fact]
    public void The_editor_has_a_row_for_the_second_kick_under_the_kick()
    {
        var rows = Drumpilot.Core.Editing.StepGrid.DefaultRows.ToList();
        rows.IndexOf(DrumInstrument.Kick2).ShouldBe(rows.IndexOf(DrumInstrument.Kick) + 1);
    }

    [Fact]
    public void Rudiments_carry_their_sticking()
    {
        var paradiddle = StarterLibrary.Courses[1].Exercises.Single(e => e.Song.Metadata.Title == "Single paradiddle").Song;
        string.Concat(paradiddle.Measures[0].Notes.Select(n => n.Sticking == Sticking.Right ? 'R' : 'L')).ShouldBe("RLRRLRLLRLRRLRLL");
        paradiddle.Measures[0].Notes.Count(n => n.Dynamic == Dynamic.Accent).ShouldBe(4);
    }
}
