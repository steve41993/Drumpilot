namespace Drumpilot.App.ViewModels;

/// <summary>
/// Hands the latest value of a fast stream to the UI thread (#226): the hi-hat pedal sends a controller message for every step it moves,
/// a hundred a second on some modules and up to a thousand on others. One post is pending at a time; values that arrive meanwhile
/// replace each other, so the UI shows where the pedal is without a closure and a dispatcher operation per message.
/// </summary>
/// <param name="post">Runs an action on the UI thread.</param>
/// <param name="show">Shows a value, on the UI thread.</param>
public sealed class LatestOnUi<T>
{
    private readonly object _gate = new();
    private readonly Action<Action> _post;
    private readonly Action<T> _show;
    private readonly Action _drain;
    private T _latest = default!;
    private int _pending;

    public LatestOnUi(Action<Action> post, Action<T> show)
    {
        _post = post;
        _show = show;
        _drain = Drain;
    }

    /// <summary>A new value, on any thread.</summary>
    public void Set(T value)
    {
        lock (_gate)
            _latest = value;
        if (Interlocked.Exchange(ref _pending, 1) == 0)
            _post(_drain);
    }

    private void Drain()
    {
        // Cleared before the read: a value set after it posts again, so the last one is always shown.
        Interlocked.Exchange(ref _pending, 0);
        T value;
        lock (_gate)
            value = _latest;
        _show(value);
    }
}
