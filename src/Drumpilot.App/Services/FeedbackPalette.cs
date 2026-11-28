using Avalonia;
using Avalonia.Media;

namespace Drumpilot.App.Services;

/// <summary>
/// The live feedback's colours (#87): Perfect, Early, Late, Missed. Normal, or colour-blind safe (Okabe-Ito: bluish green, blue,
/// orange, reddish purple, distinct for the common colour-vision deficiencies). The app's brushes (PerfectBrush …, used everywhere
/// through DynamicResource) and the notation's coloured layers follow it. Early and Late are also told apart by a marker before or
/// after the note in either palette, so colour is never the only signal.
/// </summary>
public static class FeedbackPalette
{
    public static IReadOnlyList<Color> Normal { get; } =
        [Color.Parse("#00B84A"), Color.Parse("#1E6BFF"), Color.Parse("#FF8A00"), Color.Parse("#F0182D")];

    public static IReadOnlyList<Color> OkabeIto { get; } =
        [Color.Parse("#009E73"), Color.Parse("#0072B2"), Color.Parse("#E69F00"), Color.Parse("#CC79A7")];

    private static readonly string[] BrushKeys = ["PerfectBrush", "EarlyBrush", "LateBrush", "MissedBrush"];

    /// <summary>
    /// The grades F, D, C, B, A, S (#149): a distinct colour each, the letter on it in a colour that reads on it. Normal: red to green
    /// with violet for S; colour-blind safe: the Okabe-Ito colours (vermillion, orange, yellow, sky blue, bluish green, blue).
    /// </summary>
    public static IReadOnlyList<(Color Fill, Color Ink)> NormalGrades { get; } =
    [
        (Color.Parse("#F0182D"), Colors.White), (Color.Parse("#FF8A00"), Color.Parse("#1B1D21")), (Color.Parse("#F2C200"), Color.Parse("#1B1D21")),
        (Color.Parse("#1E6BFF"), Colors.White), (Color.Parse("#00B84A"), Colors.White), (Color.Parse("#7B3FE4"), Colors.White),
    ];

    public static IReadOnlyList<(Color Fill, Color Ink)> OkabeItoGrades { get; } =
    [
        (Color.Parse("#D55E00"), Colors.White), (Color.Parse("#E69F00"), Color.Parse("#1B1D21")), (Color.Parse("#F0E442"), Color.Parse("#1B1D21")),
        (Color.Parse("#56B4E9"), Color.Parse("#1B1D21")), (Color.Parse("#009E73"), Colors.White), (Color.Parse("#0072B2"), Colors.White),
    ];

    /// <summary>F, D, C, B, A, S in the palette in use.</summary>
    public static IReadOnlyList<(Color Fill, Color Ink)> CurrentGrades => IsColourBlind ? OkabeItoGrades : NormalGrades;

    private static readonly string[] GradeNames = ["F", "D", "C", "B", "A", "S"];

    public static bool IsColourBlind { get; private set; }

    /// <summary>Perfect, Early, Late, Missed in the palette in use.</summary>
    public static IReadOnlyList<Color> Current => IsColourBlind ? OkabeIto : Normal;

    /// <summary>The palette changed (views re-colour their notation).</summary>
    public static event Action? Changed;

    public static void Apply(bool colourBlind)
    {
        IsColourBlind = colourBlind;
        if (Application.Current is { } app)
            for (var i = 0; i < BrushKeys.Length; i++)
                app.Resources[BrushKeys[i]] = new SolidColorBrush(Current[i]);
        if (Application.Current is { } application)
            for (var i = 0; i < GradeNames.Length; i++)
            {
                // Styles pick them by the grade letter: Border.grade[Tag=A], ProgressBar.accuracy[Tag=A] (Styles/Controls.axaml).
                application.Resources["Grade" + GradeNames[i] + "Brush"] = new SolidColorBrush(CurrentGrades[i].Fill);
                application.Resources["Grade" + GradeNames[i] + "InkBrush"] = new SolidColorBrush(CurrentGrades[i].Ink);
            }
        Changed?.Invoke();
    }
}
