namespace Drumpilot.Data;

/// <summary>One channel of a song's mix (#66): volume 0–1 and mute.</summary>
public sealed record ChannelMix(double Volume, bool Muted)
{
    public static readonly ChannelMix Full = new(1, false);
}

/// <summary>
/// The mixer of a library song (#66): click, drums, band, backing track and each instrument of the band (by track index). Kept with
/// the item, so a song sounds the same the next time; solo is not kept (a practice moment, not a setting).
/// </summary>
public sealed record SongMix
{
    public required ChannelMix Metronome { get; init; }
    public required ChannelMix Drums { get; init; }
    public required ChannelMix Band { get; init; }
    public required ChannelMix Backing { get; init; }

    /// <summary>
    /// The volume of the backing recording's own drums, 0–1, once a drumless version exists (#157): a channel of its own next to
    /// <see cref="Backing"/>, which then plays the recording without them (#166); null = 0 (owner: the drums are removed to be gone;
    /// 10–20 % fills the dips where they were).
    /// </summary>
    public double? BackingDrums { get; init; }

    /// <summary>The recording's own drums are muted (#166), whatever their level; the level stays for when they are unmuted.</summary>
    public bool BackingDrumsMuted { get; init; }

    /// <summary>The instruments that differ from full volume, unmuted.</summary>
    public IReadOnlyDictionary<int, ChannelMix> Tracks { get; init; } = new Dictionary<int, ChannelMix>();

    public ChannelMix Track(int index) => Tracks.GetValueOrDefault(index) ?? ChannelMix.Full;

    public SongMix WithTrack(int index, ChannelMix mix)
    {
        var tracks = new Dictionary<int, ChannelMix>(Tracks);
        if (mix == ChannelMix.Full)
            tracks.Remove(index);
        else
            tracks[index] = mix;
        return this with { Tracks = tracks };
    }
}
