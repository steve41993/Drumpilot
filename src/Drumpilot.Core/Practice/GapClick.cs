using Drumpilot.Core.Judging;

namespace Drumpilot.Core.Practice;

/// <summary>How the gap click (#44) silences the metronome (owner refinement: all four are wanted).</summary>
public enum GapClickMode
{
    Off,

    /// <summary>A fixed pattern: <see cref="GapClickSettings.BarsOn"/> bars with clicks, then <see cref="GapClickSettings.BarsOff"/> without.</summary>
    Pattern,

    /// <summary>Every bar after the first is silent with <see cref="GapClickSettings.RandomPercent"/> % probability.</summary>
    Random,

    /// <summary>The last bars of every four are silent: more of them the better the player stays in time there (1–3).</summary>
    Progressive,

    /// <summary>Clicks only on some beats of every bar (<see cref="GapClickSettings.Beats"/>).</summary>
    Beats,
}

/// <summary>The beats that click in <see cref="GapClickMode.Beats"/>.</summary>
public enum GapBeats
{
    /// <summary>The backbeat: 2 and 4 (every even beat).</summary>
    TwoAndFour,

    /// <summary>Only the downbeat.</summary>
    One,

    /// <summary>1 and 3 (every odd beat).</summary>
    OneAndThree,
}

public sealed record GapClickSettings(GapClickMode Mode, int BarsOn = 2, int BarsOff = 2, int RandomPercent = 30, GapBeats Beats = GapBeats.TwoAndFour);

/// <summary>
/// The gap click (#44): says for the n-th bar of a run (0 = the first after the count-in, loop rounds counted on) whether the
/// metronome is silent. Asked once per bar, one bar ahead. Progressive starts with one silent bar in four and is told after each
/// four bars how the silent ones went: on time (no miss, mean offset within the Perfect window) adds one, a miss or a mean offset
/// beyond the Early / Late window takes one away.
/// </summary>
public sealed class GapClick(GapClickSettings settings, Random? random = null)
{
    public const int Cycle = 4;

    private readonly Random _random = random ?? new Random();

    public GapClickSettings Settings { get; } = settings;

    /// <summary>Progressive: the silent bars of every four (1–3).</summary>
    public int Level { get; private set; } = 1;

    public bool IsSilent(int bar) => Settings.Mode switch
    {
        GapClickMode.Pattern => Settings.BarsOff > 0 && bar % (Math.Max(1, Settings.BarsOn) + Settings.BarsOff) >= Math.Max(1, Settings.BarsOn),
        GapClickMode.Random => bar > 0 && _random.Next(100) < Settings.RandomPercent,
        GapClickMode.Progressive => bar % Cycle >= Cycle - Level,
        _ => false,
    };

    /// <summary>Progressive: four bars are over; <paramref name="silent"/> holds the judgements of their silent bars.</summary>
    public void CycleDone(JudgingTally silent, JudgingSettings windows)
    {
        if (Settings.Mode != GapClickMode.Progressive || silent.Notes == 0)
            return;
        var mean = Math.Abs(silent.Offsets?.MeanMs ?? 0);
        if (silent.Missed == 0 && mean <= windows.PerfectMs)
            Level = Math.Min(Cycle - 1, Level + 1);
        else if (silent.Missed > 0 || mean > windows.HitMs)
            Level = Math.Max(1, Level - 1);
    }

    /// <summary>The metronome's beat mask (bit n − 1 = beat n clicks) for Beats; 0 = every beat.</summary>
    public int BeatMask => Settings.Mode != GapClickMode.Beats ? 0 : Settings.Beats switch
    {
        GapBeats.One => 0b1,
        GapBeats.OneAndThree => 0x55555555,
        _ => unchecked((int)0xAAAAAAAA),
    };
}
