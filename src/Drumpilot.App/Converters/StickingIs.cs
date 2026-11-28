using Avalonia.Data.Converters;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Converters;

/// <summary>Highlights the sticking segment of the note at the cursor; an empty cell (null) highlights none.</summary>
public static class StickingIs
{
    public static FuncValueConverter<Sticking?, bool> Right { get; } = new(s => s == Sticking.Right);
    public static FuncValueConverter<Sticking?, bool> Left { get; } = new(s => s == Sticking.Left);
    public static FuncValueConverter<Sticking?, bool> None { get; } = new(s => s == Sticking.None);
}
