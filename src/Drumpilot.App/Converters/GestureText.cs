using Avalonia.Data.Converters;
using Avalonia.Input;

namespace Drumpilot.App.Converters;

/// <summary>A shortcut text such as "Shift+Space" as a key gesture, e.g. for the gesture column of a menu entry.</summary>
public static class GestureText
{
    public static FuncValueConverter<string?, KeyGesture?> Parse { get; } = new(s => string.IsNullOrEmpty(s) ? null : KeyGesture.Parse(s));
}
