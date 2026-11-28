using System.Globalization;
using Avalonia.Input;

namespace Drumpilot.App.Commands;

/// <summary>Where a shortcut is active. Global shortcuts work in every view.</summary>
public enum CommandScope
{
    Global,
    Library,
    Editor,
    Play,
    Settings,
    Import,
    Courses,
    Align,
    DrumlessAlign,
    Metronome,
}

/// <summary>A user-invokable command with its default keyboard shortcut.</summary>
/// <param name="allowInTextInput">False for commands whose shortcut a focused text box needs itself (Ctrl+Z, Ctrl+C, …).</param>
public sealed class AppCommand(string id, string title, IReadOnlyList<KeyGesture> gestures, CommandScope scope, Action execute,
    bool allowInTextInput = true)
{
    public string Id { get; } = id;
    public string Title { get; } = title;

    /// <summary>Primary gesture (shown in the UI).</summary>
    public KeyGesture Gesture { get; } = gestures[0];

    /// <summary>All gestures, including layout alternatives (e.g. "+" is Shift+= on US keyboards, a plain key on German ones).</summary>
    public IReadOnlyList<KeyGesture> Gestures { get; } = gestures;

    public CommandScope Scope { get; } = scope;
    public bool AllowInTextInput { get; } = allowInTextInput;
    public string GestureText { get; } = CommandRegistry.Format(gestures[0]);

    /// <summary>Title with shortcut, for tooltips and menus, e.g. "Library (Ctrl+1)".</summary>
    public string TitleWithGesture => $"{Title} ({GestureText})";

    public void Execute() => execute();
}

/// <summary>
/// Single source of truth for keyboard shortcuts (#83): menus, tooltips and the cheat sheet read from here, and the key
/// handling of the main window dispatches through it. Designed so gestures can become user-configurable later.
/// </summary>
public sealed class CommandRegistry
{
    private readonly List<AppCommand> _commands = [];

    public IReadOnlyList<AppCommand> Commands => _commands;

    public AppCommand Register(string id, string title, string gesture, CommandScope scope, Action execute, bool allowInTextInput = true) =>
        Register(id, title, [gesture], scope, execute, allowInTextInput);

    /// <param name="gestures">Primary gesture first, then alternatives.</param>
    public AppCommand Register(string id, string title, IReadOnlyList<string> gestures, CommandScope scope, Action execute,
        bool allowInTextInput = true)
    {
        if (_commands.Any(c => c.Id == id))
            throw new InvalidOperationException($"Command '{id}' is already registered.");
        if (gestures.Count == 0)
            throw new ArgumentException("At least one gesture is required.", nameof(gestures));
        var command = new AppCommand(id, title, gestures.Select(KeyGesture.Parse).ToArray(), scope, execute, allowInTextInput);
        _commands.Add(command);
        return command;
    }

    public AppCommand Get(string id) => _commands.Single(c => c.Id == id);

    /// <summary>Commands usable in a view: the global ones plus those of the view's scope.</summary>
    public IEnumerable<AppCommand> ForScope(CommandScope scope) =>
        _commands.Where(c => c.Scope == CommandScope.Global || c.Scope == scope);

    /// <summary>Pairs of commands that would react to the same gesture in the same view.</summary>
    public IEnumerable<(AppCommand First, AppCommand Second)> Conflicts()
    {
        for (var i = 0; i < _commands.Count; i++)
            for (var j = i + 1; j < _commands.Count; j++)
            {
                var a = _commands[i];
                var b = _commands[j];
                var overlap = a.Scope == b.Scope || a.Scope == CommandScope.Global || b.Scope == CommandScope.Global;
                if (overlap && a.Gestures.Any(ga => b.Gestures.Any(gb => SameGesture(ga, gb))))
                    yield return (a, b);
            }
    }

    /// <summary>Runs the command bound to the key in the active scope. Returns true if one was executed.</summary>
    /// <param name="textInputFocused">A text box has focus: plain keys belong to it, only modified keys and F-keys are shortcuts.</param>
    public bool TryExecute(Key key, KeyModifiers modifiers, CommandScope activeScope, bool textInputFocused)
    {
        var command = ForScope(activeScope)
            .Where(c => c.Gestures.Any(g => g.Key == key && g.KeyModifiers == modifiers))
            .OrderBy(c => c.Scope == CommandScope.Global ? 1 : 0) // a view's own command wins
            .FirstOrDefault();
        if (command is null || (textInputFocused && (!command.AllowInTextInput || !WorksInTextInput(command.Gesture))))
            return false;
        command.Execute();
        return true;
    }

    public static bool WorksInTextInput(KeyGesture gesture) =>
        gesture.KeyModifiers.HasFlag(KeyModifiers.Control)
        || gesture.KeyModifiers.HasFlag(KeyModifiers.Alt)
        || gesture.Key is >= Key.F1 and <= Key.F24;

    /// <summary>Human-readable gesture, e.g. "Ctrl+1", "Shift+R", "Space", "F11".</summary>
    public static string Format(KeyGesture gesture)
    {
        var parts = new List<string>();
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (gesture.KeyModifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        parts.Add(gesture.Key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)(gesture.Key - Key.D0)).ToString(CultureInfo.InvariantCulture),
            Key.OemComma => ",",
            Key.OemPlus or Key.Add => "Plus",
            Key.OemMinus or Key.Subtract => "Minus",
            Key.Left => "←",
            Key.Right => "→",
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Escape => "Esc",
            Key.Return => "Enter",
            Key.PageUp => "PgUp", // Prior and PageUp share a value; ToString() would say "Prior"
            Key.PageDown => "PgDn",
            Key.Delete => "Del",
            Key.Back => "Backspace",
            Key.Insert => "Ins",
            _ => gesture.Key.ToString(),
        });
        return string.Join("+", parts);
    }

    private static bool SameGesture(KeyGesture a, KeyGesture b) => a.Key == b.Key && a.KeyModifiers == b.KeyModifiers;
}
