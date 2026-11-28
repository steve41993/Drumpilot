using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Drumpilot.App.Resources;
using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.App.ViewModels;

public enum SuggestionState
{
    Open,
    Accepted,
    Rejected,
}

/// <summary>A cleanup suggested by an assistant (#128) in the review's list: what, why, how sure, and the player's answer.</summary>
public sealed partial class SuggestionRow(NoteSuggestion suggestion, string text) : ObservableObject
{
    public NoteSuggestion Suggestion { get; } = suggestion;
    public string Text { get; } = text;
    public string Reason => Suggestion.Reason;
    public string ConfidenceText => $"{Math.Round(Suggestion.Confidence * 100).ToString(CultureInfo.CurrentCulture)} %";

    /// <summary>A flag only (unsure, or no change given): it can be dismissed, not accepted.</summary>
    public bool CanAccept => !Suggestion.IsFlagOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(IsAccepted), nameof(IsRejected))]
    private SuggestionState _state;

    public bool IsOpen => State == SuggestionState.Open;
    public bool IsAccepted => State == SuggestionState.Accepted;
    public bool IsRejected => State == SuggestionState.Rejected;
}

/// <summary>
/// #128: an assistant's cleanup suggestions in the import review (owner decision: on demand, through the MCP server; the app itself
/// calls no AI service). Suggestions point at notes of the converted file; the accepted ones are applied over the conversion (so a
/// change of track, grid or sounds keeps them where their notes still are), the open ones are highlighted in the preview.
/// </summary>
public sealed partial class ImportPageViewModel
{
    private static readonly CompositeFormat SuggestionPlaceFormat = CompositeFormat.Parse(Strings.ImportSuggestionPlace);
    private static readonly CompositeFormat SuggestionsFormat = CompositeFormat.Parse(Strings.ImportSuggestionsText);
    private static readonly CompositeFormat SuggestionBarFormat = CompositeFormat.Parse(Strings.ImportClusterBar);

    public ObservableCollection<SuggestionRow> Suggestions { get; } = [];

    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>"4 suggestions · 2 accepted · 1 rejected".</summary>
    [ObservableProperty]
    private string _suggestionsText = "";

    /// <summary>Highlight colours of the suggested notes (layers of the preview): sure (80 % and up), likely, a flag only.</summary>
    public static IReadOnlyList<Color> SuggestionColors { get; } = [Color.Parse("#2563EB"), Color.Parse("#D97706"), Color.Parse("#8B95A1")];

    /// <summary>The preview's notes with an open suggestion and their colour layer.</summary>
    [ObservableProperty]
    private IReadOnlyDictionary<NoteRef, int>? _suggestionHeads;

    /// <summary>The converted file with the accepted suggestions: what is previewed, practised and stored.</summary>
    private Song? Edited => _converted is null ? null
        : NoteSuggestion.Apply(_converted, Suggestions.Where(s => s.IsAccepted).Select(s => s.Suggestion));

    /// <summary>The converted file as an assistant reads it (bars of the file, 1-based; before the start bar and the cleanups).</summary>
    public Song? Converted => _converted;

    /// <summary>
    /// Takes an assistant's suggestions (#128): each must point at a note of the converted file. A new suggestion for a note replaces an
    /// open one for it. Returns how many were taken and why the others were not.
    /// </summary>
    public (int Added, IReadOnlyList<string> Refused) AddSuggestions(IReadOnlyList<NoteSuggestion> suggestions)
    {
        if (_converted is null)
            return (0, ["No import is being reviewed."]);
        var refused = new List<string>();
        var added = 0;
        foreach (var (s, i) in suggestions.Select((s, i) => (s, i + 1)))
        {
            if (s.Find(_converted) is null)
            {
                refused.Add($"Suggestion {i}: bar {s.Bar} has no {s.Instrument} at offset {s.Offset}.");
                continue;
            }
            if (Suggestions.FirstOrDefault(r => r.IsOpen && r.Suggestion.Bar == s.Bar && r.Suggestion.Offset == s.Offset && r.Suggestion.Instrument == s.Instrument) is { } old)
                Suggestions.Remove(old);
            Suggestions.Add(new SuggestionRow(s, Describe(s)));
            added++;
        }
        SuggestionsChanged();
        return (added, refused);
    }

    // "Bar 12, beat 2.5: Hi-hat pedal → Hi-hat", "… : Crash 2 – remove", or just the note for a flag.
    private string Describe(NoteSuggestion s)
    {
        var culture = CultureInfo.CurrentCulture;
        var beat = (1 + (double)s.Offset / _converted!.Measures[s.Bar - 1].TimeSignature.TicksPerBeat).ToString("0.##", culture);
        var change = s.IsFlagOnly ? "" : s.Remove ? " – " + Strings.ImportSuggestionRemove
            : " → " + string.Join(", ", new[] { s.To is { } to ? NoteText.Instrument(to) : null, s.ToArticulation?.ToString().ToLower(culture) }.Where(t => t is not null));
        return string.Format(culture, SuggestionPlaceFormat, s.Bar, beat, NoteText.Instrument(s.Instrument)) + change;
    }

    [RelayCommand]
    private void AcceptSuggestion(SuggestionRow row) => Answer([row], SuggestionState.Accepted);

    [RelayCommand]
    private void RejectSuggestion(SuggestionRow row) => Answer([row], SuggestionState.Rejected);

    [RelayCommand]
    private void AcceptAllSuggestions() => Answer([.. Suggestions.Where(s => s.IsOpen && s.CanAccept)], SuggestionState.Accepted);

    [RelayCommand]
    private void RejectAllSuggestions() => Answer([.. Suggestions.Where(s => s.IsOpen)], SuggestionState.Rejected);

    private void Answer(IReadOnlyList<SuggestionRow> rows, SuggestionState state)
    {
        foreach (var row in rows.Where(r => state != SuggestionState.Accepted || r.CanAccept))
            row.State = row.State == state ? SuggestionState.Open : state; // answering again takes it back
        SuggestionsChanged();
    }

    /// <summary>Shows the suggestion's bar in the preview.</summary>
    [RelayCommand]
    private void ShowSuggestion(SuggestionRow row)
    {
        foreach (var s in Sections)
            s.IsSelected = false;
        ShowPreview(row.Suggestion.Bar - 1, PreviewBars, string.Format(CultureInfo.CurrentCulture, SuggestionBarFormat, row.Suggestion.Bar));
    }

    private void SuggestionsChanged()
    {
        OnPropertyChanged(nameof(HasSuggestions));
        var culture = CultureInfo.CurrentCulture;
        SuggestionsText = Suggestions.Count == 0 ? "" : string.Format(culture, SuggestionsFormat, Suggestions.Count,
            Suggestions.Count(s => s.IsAccepted), Suggestions.Count(s => s.IsRejected));
        if (_converted is not null)
        {
            _clusters = Playability.Check(Edited!); // a removed cymbal may make a bar playable (#127)
            UpdateClusters();
            ShowPreview(_previewFirst, _previewCount, _previewName);
        }
        OnPropertyChanged(nameof(BarsChangedText));
    }

    // The open suggestions in the preview's bars, coloured by how sure they are.
    private Dictionary<NoteRef, int> HeadsIn(Song preview, int first)
    {
        var heads = new Dictionary<NoteRef, int>();
        foreach (var row in Suggestions.Where(r => r.IsOpen))
        {
            var index = row.Suggestion.Bar - 1 - first;
            if (index < 0 || index >= preview.Measures.Count)
                continue;
            if (preview.Measures[index].Notes.FirstOrDefault(n => n.Offset == row.Suggestion.Offset && n.Instrument == row.Suggestion.Instrument) is { } note)
                heads[new NoteRef(index, note)] = row.Suggestion.IsFlagOnly ? 2 : row.Suggestion.Confidence >= 0.8 ? 0 : 1;
        }
        return heads;
    }
}
