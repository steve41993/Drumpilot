using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Drumpilot.App.ViewModels;

public enum DialogChoice
{
    Primary,
    Secondary,
    Cancel,
}

/// <summary>A question with up to three answers; Enter picks the primary, Esc cancels.</summary>
/// <param name="Secondary">Optional middle button (e.g. "Discard").</param>
public sealed record DialogRequest(string Title, string Message, string Primary, string? Secondary, string Cancel);

/// <summary>Asks the user something; the view models depend on this, tests answer it directly.</summary>
public interface IDialogs
{
    Task<DialogChoice> AskAsync(DialogRequest request);
}

/// <summary>The dialog overlay of the main window (one question at a time).</summary>
public sealed partial class DialogHost : ObservableObject, IDialogs
{
    private TaskCompletionSource<DialogChoice>? _pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private DialogRequest? _request;

    public bool IsOpen => Request is not null;

    public Task<DialogChoice> AskAsync(DialogRequest request)
    {
        _pending?.TrySetResult(DialogChoice.Cancel);
        _pending = new TaskCompletionSource<DialogChoice>();
        Request = request;
        return _pending.Task;
    }

    [RelayCommand]
    public void Choose(DialogChoice choice)
    {
        var pending = _pending;
        _pending = null;
        Request = null;
        pending?.TrySetResult(choice);
    }
}
