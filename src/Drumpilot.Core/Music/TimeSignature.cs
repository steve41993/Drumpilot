using System.Text.Json.Serialization;

namespace Drumpilot.Core.Music;

/// <summary>Musical positions are measured in ticks; a quarter note has <see cref="PerQuarter"/> ticks.</summary>
public static class Ticks
{
    /// <summary>Same resolution as alphaTab and most MIDI tools. Divisible by 3 for triplets down to 1/64T.</summary>
    public const int PerQuarter = 960;
}

public readonly record struct TimeSignature
{
    // Structs always have an implicit parameterless constructor; JSON must use this validating one.
    [JsonConstructor]
    public TimeSignature(int numerator, int denominator)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(numerator, 1);
        if (denominator is not (1 or 2 or 4 or 8 or 16 or 32))
            throw new ArgumentOutOfRangeException(nameof(denominator), denominator, "Denominator must be a power of two between 1 and 32.");
        Numerator = numerator;
        Denominator = denominator;
    }

    public int Numerator { get; }
    public int Denominator { get; }

    [JsonIgnore]
    public long TicksPerBeat => Ticks.PerQuarter * 4L / Denominator;

    [JsonIgnore]
    public long TicksPerMeasure => Numerator * TicksPerBeat;

    public static TimeSignature FourFour { get; } = new(4, 4);

    public override string ToString() => $"{Numerator}/{Denominator}";
}
