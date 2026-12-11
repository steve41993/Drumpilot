using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Music;

public class PlayOrderTests
{
    private static Measure Bar => new();

    /// <summary>Written measure numbers (1-based, like in the score) in playing order.</summary>
    private static int[] Played(params Measure[] measures) =>
        PlayOrder.Build(measures).Select(pm => pm.WrittenIndex + 1).ToArray();

    [Fact]
    public void Without_repeats_measures_play_in_order() =>
        Played(Bar, Bar, Bar).ShouldBe([1, 2, 3]);

    [Fact]
    public void Simple_repeat_plays_the_section_twice() =>
        Played(Bar, Bar with { RepeatStart = true }, Bar with { RepeatCount = 2 }, Bar)
            .ShouldBe([1, 2, 3, 2, 3, 4]);

    [Fact]
    public void Repeat_end_without_start_goes_back_to_the_beginning() =>
        Played(Bar, Bar with { RepeatCount = 2 }, Bar).ShouldBe([1, 2, 1, 2, 3]);

    [Fact]
    public void Repeat_count_three_plays_three_passes() =>
        Played(Bar with { RepeatStart = true, RepeatCount = 3 }, Bar).ShouldBe([1, 1, 1, 2]);

    [Fact]
    public void First_and_second_ending()
    {
        // |: 1 2 |1. 3 :|2. 4 | 5
        Played(Bar with { RepeatStart = true }, Bar, Bar with { Volta = [1], RepeatCount = 2 }, Bar with { Volta = [2] }, Bar)
            .ShouldBe([1, 2, 3, 1, 2, 4, 5]);
    }

    [Fact]
    public void An_ending_marked_on_its_first_bar_reaches_to_the_repeat_end()
    {
        // #232, "Still Loving You": Guitar Pro marks only the first bar of an ending. |: 1 2 |1. 3 4 5 :|2. 6 | 7
        Played(Bar with { RepeatStart = true }, Bar, Bar with { Volta = [1] }, Bar, Bar with { RepeatCount = 2 }, Bar with { Volta = [2] }, Bar)
            .ShouldBe([1, 2, 3, 4, 5, 1, 2, 6, 7]);
    }

    [Fact]
    public void A_repeat_whose_start_was_cut_off_goes_back_to_the_first_bar_and_plays_the_second_ending()
    {
        // #232: the import left out the drumless bars with the repeat start. 1 |1. 2 3 :|2. 4 | 5
        Played(Bar, Bar with { Volta = [1] }, Bar with { RepeatCount = 2 }, Bar with { Volta = [2] }, Bar)
            .ShouldBe([1, 2, 3, 1, 4, 5]);
    }

    [Fact]
    public void A_last_ending_marked_on_one_bar_stays_one_bar()
    {
        // |: 1 |1. 2 :|2. 3 | 4 | 5 :| — no ending after the second repeat end: bars 4 and 5 are not part of ending 2.
        Played(Bar with { RepeatStart = true }, Bar with { Volta = [1], RepeatCount = 2 }, Bar with { Volta = [2] }, Bar, Bar with { RepeatCount = 2 })
            .ShouldBe([1, 2, 1, 3, 4, 5, 4, 5]);
    }

    [Fact]
    public void Ending_for_passes_one_and_two_then_three()
    {
        // |: 1 |1.2. 2 :|3. 3 |  (three passes)
        Played(Bar with { RepeatStart = true }, Bar with { Volta = [1, 2], RepeatCount = 3 }, Bar with { Volta = [3] })
            .ShouldBe([1, 2, 1, 2, 1, 3]);
    }

    [Fact]
    public void Second_repeat_group_after_voltas_starts_fresh()
    {
        // |: 1 |1. 2 :|2. 3 | 4 :|  → the second repeat (bar 4) goes back to bar 4's group start (after the voltas)
        var order = Played(
            Bar with { RepeatStart = true }, Bar with { Volta = [1], RepeatCount = 2 }, Bar with { Volta = [2] },
            Bar with { RepeatCount = 2 });
        order.ShouldBe([1, 2, 1, 3, 4, 4]);
    }

    [Fact]
    public void Da_capo_al_fine_stops_at_fine_without_repeats()
    {
        // |: 1 2(Fine) :| 3 D.C. al Fine  →  1 2 1 2 3 | 1 2
        Played(Bar with { RepeatStart = true }, Bar with { Marker = Marker.Fine, RepeatCount = 2 }, Bar with { Jump = Jump.DaCapoAlFine })
            .ShouldBe([1, 2, 1, 2, 3, 1, 2]);
    }

    [Fact]
    public void Dal_segno_al_coda()
    {
        // 1 2(Segno) 3(To Coda) 4(D.S. al Coda) 5(Coda) 6
        Played(Bar, Bar with { Marker = Marker.Segno }, Bar with { Jump = Jump.ToCoda }, Bar with { Jump = Jump.DalSegnoAlCoda },
                Bar with { Marker = Marker.Coda }, Bar)
            .ShouldBe([1, 2, 3, 4, 2, 3, 5, 6]);
    }

    [Fact]
    public void To_coda_is_ignored_before_the_jump() =>
        Played(Bar with { Jump = Jump.ToCoda }, Bar with { Marker = Marker.Coda }).ShouldBe([1, 2]);

    [Fact]
    public void After_a_jump_only_the_final_volta_is_played()
    {
        // |: 1 |1. 2 :|2. 3 | 4 D.C.  → 1 2 1 3 4 | 1 3 4
        Played(Bar with { RepeatStart = true }, Bar with { Volta = [1], RepeatCount = 2 }, Bar with { Volta = [2] },
                Bar with { Jump = Jump.DaCapo })
            .ShouldBe([1, 2, 1, 3, 4, 1, 3, 4]);
    }

    [Fact]
    public void Dal_segno_without_segno_is_ignored() =>
        Played(Bar, Bar with { Jump = Jump.DalSegno }, Bar).ShouldBe([1, 2, 3]);

    [Fact]
    public void Occurrence_and_pass_identify_repeated_bars()
    {
        var order = PlayOrder.Build([Bar with { RepeatStart = true }, Bar with { RepeatCount = 2 }]);
        order.Select(pm => (pm.WrittenIndex, pm.Occurrence, pm.Pass)).ShouldBe([(0, 1, 1), (1, 1, 1), (0, 2, 2), (1, 2, 2)]);
    }

    [Fact]
    public void Start_ticks_accumulate_measure_lengths_including_signature_changes()
    {
        var order = PlayOrder.Build([Bar, Bar with { TimeSignature = new TimeSignature(7, 8) }, Bar]);
        order.Select(pm => pm.StartTick).ShouldBe([0L, 3840L, 3840L + 3360L]);
    }

    [Fact]
    public void Empty_song_has_no_played_measures() =>
        PlayOrder.Build([]).ShouldBeEmpty();
}
