using Drumpilot.Core.Music;

namespace Drumpilot.Midi.Tests;

public class MappingLearnerTests
{
    private static readonly MappedPad Snare = new(DrumInstrument.Snare);
    private static readonly MappedPad HiHat = new(DrumInstrument.HiHat);

    private static MidiMessage Hit(int note, int velocity) => MidiMessage.NoteOnMessage(note, velocity, 0);

    private static MidiMessage Cc(int controller, int value) => new(0, 0xB9, (byte)controller, (byte)value);

    [Fact]
    public void A_soft_and_a_hard_hit_learn_the_pad_with_its_velocity_range()
    {
        var learner = new MappingLearner([new LearnStep(Snare), new LearnStep(HiHat)]);
        learner.Read(Hit(8, 12)).Kind.ShouldBe(LearnResultKind.Heard);
        learner.Read(new MidiMessage(0, 0x99, 8, 0)).Kind.ShouldBe(LearnResultKind.Ignored); // note-off
        learner.Read(Hit(8, 120)).Kind.ShouldBe(LearnResultKind.Heard); // the step collects until Next (#118)
        var result = learner.Next();
        result.Kind.ShouldBe(LearnResultKind.PadLearned);
        (result.Learned!.Pad, result.Learned.Notes.Single(), result.Learned.VelocityMin, result.Learned.VelocityMax).ShouldBe((Snare, 8, 12, 120));
        learner.Current!.Pad.ShouldBe(HiHat);
    }

    [Fact]
    public void All_zones_hit_in_a_step_are_learned()
    {
        // #118: e.g. a hi-hat's bow and edge go into one row.
        var learner = new MappingLearner([new LearnStep(Snare)]);
        learner.Read(Hit(38, 20));
        learner.Read(Hit(8, 110));
        learner.Read(Hit(38, 90));
        learner.HeardNotes.ShouldBe([38, 8]);
        learner.Next().Learned!.Notes.ShouldBe([38, 8]);
        learner.IsFinished.ShouldBeTrue();
    }

    [Fact]
    public void Hits_too_close_in_velocity_keep_the_full_range()
    {
        var learner = new MappingLearner([new LearnStep(Snare)]);
        learner.Read(Hit(38, 90));
        learner.Read(Hit(38, 100));
        var result = learner.Next();
        result.RangeKept.ShouldBeTrue();
        (result.Learned!.VelocityMin, result.Learned.VelocityMax).ShouldBe((1, 127));
    }

    [Fact]
    public void A_note_learned_for_one_pad_is_not_taken_by_a_later_pad()
    {
        var snareRim = new MappedPad(DrumInstrument.Snare, Zone.Rim);
        var learner = new MappingLearner([new LearnStep(Snare), new LearnStep(snareRim)]);
        learner.Read(Hit(38, 20));
        learner.Next();
        learner.Read(Hit(38, 30)); // the module sends the head note for the rim too
        var rim = learner.Next();
        rim.Learned!.Notes.ShouldBeEmpty();
        rim.SharedWith.ShouldBe(Snare);
    }

    [Fact]
    public void Hi_hat_notes_heard_with_the_pedal_open_become_its_open_notes()
    {
        // #118: the pedal decides open / closed; the open notes are only the fallback without pedal data.
        var learner = new MappingLearner([new LearnStep(HiHat)]);
        learner.Read(Cc(4, 127)); // closed
        learner.Read(Hit(42, 30));
        learner.Read(Hit(22, 100));
        learner.Read(Cc(4, 10)); // open
        learner.Read(Hit(46, 60));
        learner.Next().Learned!.ShouldSatisfyAllConditions(
            l => l.Notes.ShouldBe([42, 22, 46]),
            l => l.OpenNotes.ShouldBe([46]));

        var noPedal = new MappingLearner([new LearnStep(HiHat)]);
        noPedal.Read(Hit(42, 30));
        noPedal.Read(Hit(26, 100));
        noPedal.Next().Learned!.OpenNotes.ShouldBe([26]); // General MIDI's open edge note
    }

    [Fact]
    public void Next_without_hits_leaves_the_pad()
    {
        var learner = new MappingLearner([new LearnStep(Snare), new LearnStep(HiHat)]);
        learner.Next().Kind.ShouldBe(LearnResultKind.Ignored);
        learner.Current!.Pad.ShouldBe(HiHat);
    }

    [Fact]
    public void The_pedal_step_finds_the_controller_and_puts_the_threshold_in_the_middle()
    {
        var learner = new MappingLearner([new LearnStep(null), new LearnStep(Snare)]);
        learner.Read(Hit(38, 100)).Kind.ShouldBe(LearnResultKind.Ignored); // hits do not count in the pedal step
        learner.Read(Cc(121, 0)).Kind.ShouldBe(LearnResultKind.Ignored); // reset controllers
        learner.Read(Cc(4, 60)).Kind.ShouldBe(LearnResultKind.PedalMoved);
        learner.Read(Cc(7, 100));
        learner.CanFinishPedal.ShouldBeFalse();
        learner.Read(Cc(4, 0));
        learner.Read(Cc(4, 127));
        learner.PedalRange.ShouldBe((4, 0, 127));
        learner.CanFinishPedal.ShouldBeTrue();
        learner.FinishPedal().ShouldBe((4, 64));
        learner.Current!.Pad.ShouldBe(Snare);
    }

    [Fact]
    public void The_half_open_step_puts_the_thresholds_around_the_half_open_position()
    {
        // #77: the range first, then hits played closed, then half-open (the medians of their pedal values).
        var learner = new MappingLearner(LearnStep.PedalCalibration);
        learner.Read(Cc(4, 0));
        learner.Read(Cc(4, 127));
        learner.FinishPedal().ShouldBe((4, 64));
        learner.Current!.Position.ShouldBe(HiHatPedalState.Closed);
        foreach (var closed in new[] { 95, 102, 98 })
        {
            learner.Read(Cc(4, closed));
            learner.Read(Hit(42, 90));
        }
        learner.FinishClosed().ShouldBe(98); // short of the pedal's end, as on the owner's kit
        learner.Current!.IsHalfOpen.ShouldBeTrue();
        learner.Read(Cc(4, 60));
        learner.Read(Hit(42, 90)).Kind.ShouldBe(LearnResultKind.Heard);
        learner.Read(Cc(4, 64));
        learner.Read(Hit(42, 90));
        learner.CanFinishPosition.ShouldBeFalse();
        learner.Read(Cc(4, 70));
        learner.Read(Hit(42, 90));
        learner.PositionValues.ShouldBe([60, 64, 70]);
        learner.CanFinishPosition.ShouldBeTrue();
        learner.FinishHalfOpen().ShouldBe((32, 81)); // open below (0 + 64) / 2, closed from (64 + 98) / 2
        learner.IsFinished.ShouldBeTrue();
    }

    [Fact]
    public void Only_hi_hat_hits_count_in_the_position_steps()
    {
        var learner = new MappingLearner([new LearnStep(null, HiHatPedalState.HalfOpen)], isHiHatNote: n => n is 42 or 8);
        learner.Read(Cc(4, 70));
        learner.Read(Hit(38, 90)).Kind.ShouldBe(LearnResultKind.Ignored); // a snare hit while the foot rests half-open
        learner.Read(Hit(8, 90)).Kind.ShouldBe(LearnResultKind.Heard);
        learner.PositionValues.ShouldBe([70]);
    }

    [Fact]
    public void Half_open_too_close_to_an_end_gives_no_band()
    {
        var learner = new MappingLearner(LearnStep.PedalCalibration);
        learner.Read(Cc(4, 0));
        learner.Read(Cc(4, 127));
        learner.FinishPedal();
        learner.Skip(); // no closed step: the range's end counts as closed
        foreach (var _ in Enumerable.Range(0, 3))
        {
            learner.Read(Cc(4, 122));
            learner.Read(Hit(42, 90));
        }
        learner.FinishHalfOpen().ShouldBe((64, null)); // the open threshold stays
    }

    [Fact]
    public void A_pedal_that_hardly_moved_cannot_be_finished()
    {
        var learner = new MappingLearner([new LearnStep(null)]);
        learner.Read(Cc(4, 50));
        learner.Read(Cc(4, 70));
        Should.Throw<InvalidOperationException>(() => learner.FinishPedal());
    }

    [Fact]
    public void Skip_leaves_a_step()
    {
        var learner = new MappingLearner([new LearnStep(Snare), new LearnStep(HiHat)]);
        learner.Read(Hit(38, 20));
        learner.Skip();
        learner.Current!.Pad.ShouldBe(HiHat);
        learner.HitCount.ShouldBe(0);
    }

    [Fact]
    public void Learn_all_covers_every_pad_and_the_pedal_after_the_foot()
    {
        var steps = MappingLearner.AllPads();
        steps.Count.ShouldBe(MappingProfile.StandardPads.Count + 1);
        var pedal = steps.ToList().FindIndex(s => s.IsPedal);
        steps[pedal - 1].Pad!.Instrument.ShouldBe(DrumInstrument.HiHatPedal);
    }
}
