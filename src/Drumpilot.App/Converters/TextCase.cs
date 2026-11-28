using System.Globalization;
using Avalonia.Data.Converters;

namespace Drumpilot.App.Converters;

/// <summary>Text transforms the mockup CSS uses (Avalonia has no text-transform): field labels and headings are in capitals.</summary>
public static class TextCase
{
    public static FuncValueConverter<string?, string?> Upper { get; } = new(s => s?.ToUpper(CultureInfo.CurrentCulture));
}
