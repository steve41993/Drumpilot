namespace Drumpilot.Audio;

/// <summary>Built-in click sounds, generated in code (no copied samples, ADR-0006), or the user's own WAV files.</summary>
public enum ClickSound
{
    Click,
    ClickHigh,
    Woodblock,
    WoodblockHigh,
    Cowbell,
    HiHat,
    Custom,
}

/// <summary>Extra clicks between the beats (quieter than the beat).</summary>
public enum Subdivision
{
    None,
    Eighths,
    Triplets,
    Sixteenths,
}

/// <summary>Metronome options (#20, refined with the owner on 2026-10-29).</summary>
public sealed record MetronomeSettings
{
    /// <summary>Clicks while the song plays; the count-in sounds either way.</summary>
    public bool Enabled { get; init; } = true;

    public ClickSound Sound { get; init; } = ClickSound.Click;

    /// <summary>The sound on beat 1 of every bar.</summary>
    public ClickSound AccentSound { get; init; } = ClickSound.ClickHigh;

    public Subdivision Subdivision { get; init; }

    public float Volume { get; init; } = 0.8f;

    /// <summary>Bars counted in before the song (0–2).</summary>
    public int CountInBars { get; init; } = 1;

    /// <summary>The count-in speaks the beat numbers ("one, two, three, four") instead of clicking.</summary>
    public bool SpokenCountIn { get; init; }

    /// <summary>A loop of the play view (#41) counts in before every round; false: it repeats seamlessly, counted in once.</summary>
    public bool CountInEveryLoop { get; init; }

    /// <summary>WAV files for <see cref="ClickSound.Custom"/> as beat or accent sound.</summary>
    public string? CustomSoundPath { get; init; }

    public string? CustomAccentPath { get; init; }
}

/// <summary>Reference playback of the notated drums (#21).</summary>
public sealed record DrumPlaybackSettings
{
    /// <summary>The notated drums play where you practise (the play view), for a song without its own mix; off by default (#209: you
    /// play them). The editor and the previews always play them.</summary>
    public bool Enabled { get; init; }

    public float Volume { get; init; } = 0.8f;

    /// <summary>An own .sf2/.sf3 file; null = the bundled Sonivox SoundFont.</summary>
    public string? SoundFontPath { get; init; }

    /// <summary>The other instruments of an imported song (#62), with the same SoundFont.</summary>
    public bool BandEnabled { get; init; } = true;

    public float BandVolume { get; init; } = 0.7f;

    /// <summary>The backing track of a song (#63).</summary>
    public bool BackingEnabled { get; init; } = true;

    public float BackingVolume { get; init; } = 0.8f;

    /// <summary>Hear the kit through Drumpilot (#75): a sound for every hit, on the clock of the click and the playback.</summary>
    public bool KitEnabled { get; init; }

    public float KitVolume { get; init; } = 0.8f;

    /// <summary>The sample kit (#86, an .sfz file) for the drum playback and the kit: null = the built-in kit, <see cref="SoundFontSounds"/>
    /// = the SoundFont's sounds.</summary>
    public string? KitPath { get; init; }

    /// <summary>The <see cref="KitPath"/> that stands for the SoundFont's sounds instead of a sample kit.</summary>
    public const string SoundFontSounds = "";

    /// <summary>Per VST3 plug-in (#110, a <see cref="KitPath"/> ending in .vst3) its saved state (base64): the kit chosen in it, its
    /// mixer …; the kit's own instance of the plug-in the song's drums use too (#200) under <see cref="KitStateKey"/>.</summary>
    public Dictionary<string, string>? VstStates { get; init; }

    /// <summary>#200: the kit's hits have sounds of their own (<see cref="KitSoundsPath"/>) instead of the song's drums' (<see cref="KitPath"/>).</summary>
    public bool KitOwnSounds { get; init; }

    /// <summary>#200: the kit's own sounds, chosen like <see cref="KitPath"/>: null = the built-in kit, <see cref="SoundFontSounds"/>, a
    /// sample kit (.sfz) or a VST3 instrument (.vst3).</summary>
    public string? KitSoundsPath { get; init; }

    /// <summary>
    /// #200: when the song's drums and the kit use the same VST3 plug-in, the kit gets an instance of its own (its own volume; the plug-in's
    /// memory and load time twice). Off: one instance plays both, and the Drums and Kit volumes are one.
    /// </summary>
    public bool KitOwnInstance { get; init; }

    /// <summary>What the kit's hits sound with (#200): their own choice, or the song's drums'.</summary>
    public string? KitChoice() => KitOwnSounds ? KitSoundsPath : KitPath;

    /// <summary>The song's drums and the kit use the same VST3 plug-in (#200).</summary>
    public bool SamePlugin() => VstPlugin.IsPlugin(KitPath) && string.Equals(KitPath, KitChoice(), StringComparison.OrdinalIgnoreCase);

    /// <summary>One plug-in instance plays the song's drums and the heard kit (#200): the Drums and Kit volumes are one, <see cref="KitVolume"/>.</summary>
    public bool SharesPlugin() => KitEnabled && SamePlugin() && !KitOwnInstance;

    /// <summary>The key of the kit's own plug-in instance's state in <see cref="VstStates"/> (#200).</summary>
    public static string KitStateKey(string path) => path + "#kit";
}
