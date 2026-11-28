using System.Globalization;
using CommunityToolkit.Mvvm.Input;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// #160: repeats and alternative endings of the bar at the cursor. The model has had them since the import (#33, `Measure.RepeatStart`,
/// `RepeatCount`, `Volta`); `PlayOrder` resolves them for playback, the play view and judging, and the notation draws them.
/// </summary>
public sealed partial class EditorPageViewModel
{
    /// <summary>Repeat end choices: none, or the passes in all (2× = play twice).</summary>
    public IReadOnlyList<Choice<int>> RepeatEndOptions { get; } =
        [new(0, "—"), .. Enumerable.Range(2, 7).Select(n => new Choice<int>(n, ":| " + n.ToString(CultureInfo.CurrentCulture) + "×"))];

    /// <summary>The current bar starts a repeat (|:).</summary>
    public bool RepeatStart => _editor.Measure.RepeatStart;

    [RelayCommand]
    private void ToggleRepeatStart() => _editor.SetRepeatStart(!_editor.Measure.RepeatStart);

    /// <summary>The current bar ends a repeat (:|) played this many times in all; "—" = no repeat end.</summary>
    public Choice<int> SelectedRepeatEnd
    {
        get => RepeatEndOptions.FirstOrDefault(o => o.Value == _editor.Measure.RepeatCount) ?? RepeatEndOptions[0];
        set
        {
            if (!_refreshing && value is not null)
                _editor.SetRepeatEnd(value.Value);
        }
    }

    /// <summary>The current bar is (part of) the 1st, 2nd or 3rd ending.</summary>
    public bool Ending1 => IsEnding(1);
    public bool Ending2 => IsEnding(2);
    public bool Ending3 => IsEnding(3);

    private bool IsEnding(int pass) => _editor.Measure.Volta?.Contains(pass) ?? false;

    /// <summary>Toggles the current bar's ending for a pass ("1", "2", "3"); a bar can be the ending of several passes (e.g. 2 and 3).</summary>
    [RelayCommand]
    private void ToggleEnding(string pass)
    {
        if (!int.TryParse(pass, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
            return;
        var passes = (_editor.Measure.Volta ?? []).ToList();
        if (!passes.Remove(p))
            passes.Add(p);
        _editor.SetVolta(passes);
    }

    // Called with every change of the bar or the song.
    private void ShowRepeats()
    {
        OnPropertyChanged(nameof(RepeatStart));
        OnPropertyChanged(nameof(SelectedRepeatEnd));
        OnPropertyChanged(nameof(Ending1));
        OnPropertyChanged(nameof(Ending2));
        OnPropertyChanged(nameof(Ending3));
    }
}
