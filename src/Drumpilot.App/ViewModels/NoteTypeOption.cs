using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.App.Commands;
using Drumpilot.App.Resources;
using Drumpilot.Core.Editing;

namespace Drumpilot.App.ViewModels;

/// <summary>One button of the note-type palette (#14): symbol, name, shortcut, and whether it is the type for new notes.</summary>
public sealed partial class NoteTypeOption(NoteType type, string symbol, string label, AppCommand command) : ObservableObject
{
    public NoteType Type { get; } = type;
    public string Symbol { get; } = symbol;
    public string Label { get; } = label;
    public string GestureText { get; } = command.GestureText;
    public string ToolTip { get; } = command.TitleWithGesture;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>The palette of mockup 10, in its order (two columns: normal/accent, ghost/flam, …).</summary>
public static class NoteTypeOptions
{
    public sealed record Definition(NoteType Type, string Id, string Symbol, string Label, string Gesture);

    public static IReadOnlyList<Definition> All { get; } =
    [
        new(NoteType.Accent, "accent", ">", Strings.NoteAccent, "A"),
        new(NoteType.Ghost, "ghost", "( )", Strings.NoteGhost, "G"),
        new(NoteType.Flam, "flam", "♪", Strings.NoteFlam, "F"),
        new(NoteType.Drag, "drag", "♬", Strings.NoteDrag, "D"),
        new(NoteType.Buzz, "buzz", "z", Strings.NoteBuzz, "Z"),
        new(NoteType.OpenHiHat, "openHiHat", "o", Strings.NoteOpenHiHat, "O"),
        new(NoteType.ClosedHiHat, "closedHiHat", "+", Strings.NoteClosedHiHat, "C"),
        new(NoteType.Rimshot, "rimshot", "◎", Strings.NoteRimshot, "R"),
        new(NoteType.CrossStick, "crossStick", "✕", Strings.NoteCrossStick, "X"),
        new(NoteType.Bell, "bell", "◆", Strings.NoteBell, "B"),
        new(NoteType.Choke, "choke", "✋", Strings.NoteChoke, "K"),
        // The Clear brush makes a note plain (#100).
        new(NoteType.Normal, "clear", "∅", Strings.NoteClearTypes, "D0"),
    ];
}
