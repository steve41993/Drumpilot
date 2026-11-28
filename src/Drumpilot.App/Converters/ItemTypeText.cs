using System.Globalization;
using Avalonia.Data.Converters;
using Drumpilot.App.Resources;
using Drumpilot.Data;

namespace Drumpilot.App.Converters;

/// <summary>Localized name of a library item type.</summary>
public sealed class ItemTypeText : IValueConverter
{
    public static ItemTypeText Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        LibraryItemType.Technique => Strings.TypeTechnique,
        LibraryItemType.Song => Strings.TypeSong,
        _ => "",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
