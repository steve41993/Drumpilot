using System.Globalization;
using Avalonia.Data.Converters;

namespace Drumpilot.App.Converters;

/// <summary>True when the bound value equals the converter parameter (highlights the chosen segment, e.g. the grid).</summary>
public sealed class EqualsParameter : IValueConverter
{
    public static EqualsParameter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
