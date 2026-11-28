using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Drumpilot.App.Converters;

/// <summary>Picks one of two theme brushes, e.g. for text runs, which cannot take style classes.</summary>
public static class BoolBrush
{
    /// <summary>True = the "missed" red (unmapped notes in the hit monitor), false = the accent blue.</summary>
    public static FuncValueConverter<bool, IBrush?> MissedOrAccent { get; } = new(b => Find(b ? "MissedBrush" : "AccentBrush"));

    private static IBrush? Find(string key) =>
        Application.Current?.TryFindResource(key, out var brush) == true ? brush as IBrush : null;
}
