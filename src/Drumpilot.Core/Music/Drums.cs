namespace Drumpilot.Core.Music;

/// <summary>A drum or cymbal of the kit. Ordered roughly from high to low staff position.</summary>
public enum DrumInstrument
{
    Crash1,
    Crash2,
    China,
    Splash,
    Ride,
    HiHat,
    HiHatPedal,
    Tom1,
    Tom2,
    Tom3,
    Tom4,
    FloorTom,
    Snare,
    Kick,
    Cowbell,
    Tambourine,
    Clap,
    Other,

    /// <summary>The second kick of a double pedal or a second bass drum (left foot, #56 refinement): written one step below the kick.</summary>
    Kick2,
}

/// <summary>Where the instrument is hit.</summary>
public enum Zone
{
    /// <summary>Head for drums, bow for cymbals.</summary>
    Default,
    Rim,
    CrossStick,
    Bell,
    Edge,
}

/// <summary>Instrument families used for lenient judging and statistics.</summary>
public enum InstrumentGroup
{
    Kick,
    Snare,
    HiHat,
    Toms,
    Crashes,
    Ride,
    Other,
}

/// <summary>How loud a note is meant to be, relative to the surrounding normal notes.</summary>
public enum Dynamic
{
    Normal,
    Ghost,
    Accent,
}

/// <summary>Playing techniques that can be combined.</summary>
[Flags]
public enum Articulation
{
    None = 0,
    Flam = 1 << 0,
    Drag = 1 << 1,
    Buzz = 1 << 2,

    /// <summary>Open hi-hat (closed is the default).</summary>
    Open = 1 << 3,
    HalfOpen = 1 << 4,

    /// <summary>Cymbal is grabbed right after the hit.</summary>
    Choke = 1 << 5,

    /// <summary>Explicit "close now" (+) on a hi-hat or hi-hat foot note. Usually derived automatically after an open hi-hat.</summary>
    Closed = 1 << 6,
}

public enum Sticking
{
    None,
    Right,
    Left,
}

public static class DrumInstrumentExtensions
{
    public static InstrumentGroup Group(this DrumInstrument instrument) => instrument switch
    {
        DrumInstrument.Kick or DrumInstrument.Kick2 => InstrumentGroup.Kick,
        DrumInstrument.Snare => InstrumentGroup.Snare,
        DrumInstrument.HiHat or DrumInstrument.HiHatPedal => InstrumentGroup.HiHat,
        DrumInstrument.Tom1 or DrumInstrument.Tom2 or DrumInstrument.Tom3 or DrumInstrument.Tom4 or DrumInstrument.FloorTom => InstrumentGroup.Toms,
        DrumInstrument.Crash1 or DrumInstrument.Crash2 or DrumInstrument.China or DrumInstrument.Splash => InstrumentGroup.Crashes,
        DrumInstrument.Ride => InstrumentGroup.Ride,
        _ => InstrumentGroup.Other,
    };

    /// <summary>Feet instruments are notated in the lower voice (stems down).</summary>
    public static bool IsPlayedWithFeet(this DrumInstrument instrument) =>
        instrument is DrumInstrument.Kick or DrumInstrument.HiHatPedal;
}
