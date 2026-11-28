using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// The Help page (#171): the help's topics with a search; a topic opens in the browser (F1 opens the current view's topic directly).
/// </summary>
public sealed partial class HelpPageViewModel(IReadOnlyList<HelpTopic> topics, Action<string> open) : PageViewModel(Strings.HelpTitle)
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Topics), nameof(NothingFound))]
    private string _search = "";

    /// <summary>The topics whose title, summary or text contains every word of the search.</summary>
    public IReadOnlyList<HelpTopic> Topics => [.. topics.Where(t => Search.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(word => t.Title.Contains(word, StringComparison.OrdinalIgnoreCase) || t.Summary.Contains(word, StringComparison.OrdinalIgnoreCase)
            || t.Text.Contains(word, StringComparison.OrdinalIgnoreCase)))];

    public bool NothingFound => topics.Count > 0 && Topics.Count == 0;

    /// <summary>The help was not built into this copy of the app.</summary>
    public bool IsMissing => topics.Count == 0;

    [RelayCommand]
    private void OpenTopic(HelpTopic topic) => open(topic.Id);

    [RelayCommand]
    private void OpenOverview() => open(HelpTopics.Index);
}
