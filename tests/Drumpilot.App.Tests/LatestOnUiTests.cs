using Drumpilot.App.ViewModels;

namespace Drumpilot.App.Tests;

/// <summary>#226: a fast stream (the hi-hat pedal) reaches the UI thread as its latest value, one post at a time.</summary>
public sealed class LatestOnUiTests
{
    private readonly Queue<Action> _posted = new();
    private readonly List<int> _shown = [];
    private readonly LatestOnUi<int> _latest;

    public LatestOnUiTests() => _latest = new LatestOnUi<int>(_posted.Enqueue, _shown.Add);

    private void RunPosted()
    {
        while (_posted.TryDequeue(out var action))
            action();
    }

    [Fact]
    public void Values_that_arrive_while_one_is_pending_post_once_and_show_the_latest()
    {
        for (var value = 1; value <= 1000; value++)
            _latest.Set(value);

        _posted.Count.ShouldBe(1);
        RunPosted();
        _shown.ShouldBe([1000]);
    }

    [Fact]
    public void A_value_after_the_post_ran_posts_again()
    {
        _latest.Set(1);
        RunPosted();
        _latest.Set(2);
        _latest.Set(3);
        RunPosted();

        _shown.ShouldBe([1, 3]);
    }

    [Fact]
    public void A_value_set_while_the_post_runs_is_shown_by_a_new_post()
    {
        var latest = new LatestOnUi<int>(_posted.Enqueue, value =>
        {
            _shown.Add(value);
            if (value == 1)
                _latestInShow!.Set(2); // arrives on the driver thread while the UI shows 1
        });
        _latestInShow = latest;
        latest.Set(1);
        RunPosted();

        _shown.ShouldBe([1, 2]);
    }

    private LatestOnUi<int>? _latestInShow;
}
