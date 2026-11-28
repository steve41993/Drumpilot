using Drumpilot.Core.Music;

namespace Drumpilot.Audio;

/// <summary>
/// Where the song is relative to the output stream: at stream frame <see cref="AnchorStream"/> the song was at
/// <see cref="AnchorSong"/>, and while playing both advance together. Immutable, so the audio thread reads it without locks.
/// </summary>
/// <param name="LoopStart">With <paramref name="LoopEnd"/>: the song frames played again and again (#23); no loop when End &lt;= Start.
/// A song position that reaches the loop end continues at its start (also after a count-in in front of the loop).</param>
public sealed record TransportState(long AnchorStream, long AnchorSong, bool Playing, TempoMap TempoMap, long LoopStart = 0, long LoopEnd = 0)
{
    public bool IsLooping => LoopEnd > LoopStart;

    public long SongFrameAt(long streamFrame) => (long)SongFrameAt((double)streamFrame);

    public double SongFrameAt(double streamFrame)
    {
        if (!Playing)
            return AnchorSong;
        var raw = AnchorSong + (streamFrame - AnchorStream);
        return IsLooping && AnchorSong < LoopEnd && raw >= LoopEnd ? LoopStart + (raw - LoopEnd) % (LoopEnd - LoopStart) : raw;
    }
}

/// <summary>
/// Play, stop and seek in song time (#19). Song frames count samples from tick 0 at the transport's tempo map; negative frames
/// are before the song (count-in). Changes take effect at the next audio buffer: they are anchored at the stream frame the
/// engine writes next, so the audio thread only ever reads one consistent <see cref="TransportState"/>.
/// </summary>
public sealed class Transport
{
    private readonly Func<long> _nextStreamFrame;
    private TransportState _state;

    public Transport(int sampleRate, Func<long> nextStreamFrame, TempoMap? tempoMap = null)
    {
        SampleRate = sampleRate;
        _nextStreamFrame = nextStreamFrame;
        _state = new TransportState(0, 0, false, tempoMap ?? new TempoMap(120));
    }

    public int SampleRate { get; }

    public TransportState State => Volatile.Read(ref _state);

    public bool IsPlaying => State.Playing;
    public TempoMap TempoMap => State.TempoMap;

    /// <summary>The song position the next buffer starts at.</summary>
    public long Position => State.SongFrameAt(_nextStreamFrame());

    public double Seconds => ToSeconds(Position);
    public double Ticks => ToTicks(Position);

    public double ToSeconds(double songFrame) => songFrame / SampleRate;
    public double ToTicks(double songFrame) => TempoMap.ToTicks(ToSeconds(songFrame));
    public long FrameAtTick(double tick) => (long)Math.Round(TempoMap.ToSeconds(tick) * SampleRate);

    public void Play() => Change((s, now) => s with { AnchorStream = now, AnchorSong = s.SongFrameAt(now), Playing = true });

    public void Stop() => Change((s, now) => s with { AnchorStream = now, AnchorSong = s.SongFrameAt(now), Playing = false });

    public void Seek(long songFrame) => Change((s, now) => s with { AnchorStream = now, AnchorSong = songFrame });

    public void SeekToTick(double tick) => Seek(FrameAtTick(tick));

    /// <summary>A new tempo map (e.g. practice speed) keeps the current musical position and the loop's bars.</summary>
    public void SetTempoMap(TempoMap tempoMap) => Change((s, now) =>
    {
        long Rescale(long frame) => (long)Math.Round(tempoMap.ToSeconds(s.TempoMap.ToTicks(ToSeconds(frame))) * SampleRate);
        return s with
        {
            AnchorStream = now, AnchorSong = Rescale(s.SongFrameAt(now)), TempoMap = tempoMap,
            LoopStart = s.IsLooping ? Rescale(s.LoopStart) : 0, LoopEnd = s.IsLooping ? Rescale(s.LoopEnd) : 0,
        };
    });

    /// <summary>Loops the ticks from <paramref name="startTick"/> to <paramref name="endTick"/> (#23); null ends the loop (playback goes on).</summary>
    public void SetLoop(double? startTick, double? endTick) => Change((s, now) =>
    {
        var position = s.SongFrameAt(now);
        return startTick is { } start && endTick is { } end && end > start
            ? s with { AnchorStream = now, AnchorSong = position, LoopStart = FrameAtTick(start), LoopEnd = FrameAtTick(end) }
            : s with { AnchorStream = now, AnchorSong = position, LoopStart = 0, LoopEnd = 0 };
    });

    private void Change(Func<TransportState, long, TransportState> change)
    {
        // UI-side changes may race each other (rare); the last one wins. The audio thread never writes.
        var now = _nextStreamFrame();
        Volatile.Write(ref _state, change(State, now));
    }
}
