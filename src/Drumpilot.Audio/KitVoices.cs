using System.Runtime.Versioning;

namespace Drumpilot.Audio;

/// <summary>
/// What plays the kit's strikes on the audio thread: the sample voices (<see cref="VoicePool"/>) or a VST3 instrument
/// (<see cref="VstVoices"/>, #110). <see cref="KitSampler"/> and <see cref="KitTrack"/> schedule; this sounds. Frames are stream frames.
/// </summary>
internal interface IKitVoices
{
    void Start(KitSounds? sounds, int key, int velocity, long at);

    void Stop(int key, int key2, long at);

    /// <summary>A MIDI message as the module sent it (#110); only a plug-in plays these.</summary>
    void Raw(int status, int data1, int data2, long at);

    void Clear();

    void Mix(Span<float> stereo, long blockStart, int frames);
}

/// <summary>
/// A VST3 instrument on the mixer (#110). One instance serves both the song's drums (<see cref="KitTrack"/>) and the player's hits
/// (<see cref="KitSampler"/>): they hand it their strikes as notes when their own strip is heard, and it renders them on its own channel,
/// which must come after theirs in the mixer (it renders what they queued for the same block). A big drum plug-in holds its kit in
/// memory (Superior Drummer 3: about 1 GB), so one instance, not one per strip.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VstInstrument(VstPlugin plugin) : IMixerSource
{
    internal VstVoices Voices { get; } = new(plugin);

    public VstPlugin Plugin => plugin;

    public void Mix(Span<float> stereo, in MixBlock block) => Voices.Render(stereo, block.StreamFrame, block.Frames);
}

/// <summary>
/// A VST3 instrument as the kit's voices (#110), fed MIDI messages at their frames (inside the block, so hits keep their timing). The
/// player's hits arrive as the drum module sent them (<see cref="Raw"/>: notes, note-offs, the hi-hat pedal, cymbal grabs), so the
/// plug-in plays them as it does standalone with the module's map. The song's strikes become a note-on and, a little later, a
/// note-off; a grab polyphonic pressure; the hi-hat closing is left to the plug-in, which knows its own chokes. Queued by
/// <see cref="KitTrack"/> and <see cref="KitSampler"/>, rendered by <see cref="VstInstrument"/>, all on the audio thread; no allocation.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class VstVoices(VstPlugin plugin) : IKitVoices
{
    private const int Capacity = 512;
    private const int Channel = 9; // MIDI channel 10, the drums'
    private static readonly int[] HiHatKeys = [42, 44, 46];

    private readonly Pending[] _pending = new Pending[Capacity];
    private readonly float[] _left = new float[VstPlugin.MaxBlock];
    private readonly float[] _right = new float[VstPlugin.MaxBlock];
    private int _count;
    private long _sequence;

    // A MIDI message due at a stream frame; Sequence keeps messages of the same frame in the order they came (a pedal before its note).
    private readonly record struct Pending(long Frame, long Sequence, int Status, int Data1, int Data2);

    public VstPlugin Plugin => plugin;

    public void Start(KitSounds? sounds, int key, int velocity, long at)
    {
        if ((uint)key >= 128)
            return;
        Raw(0x90 | Channel, key, Math.Clamp(velocity, 1, 127), at);
        Raw(0x80 | Channel, key, 0, at + plugin.SampleRate / 5); // drum plug-ins ignore the length; samplers want an end
    }

    public void Stop(int key, int key2, long at)
    {
        foreach (var k in (ReadOnlySpan<int>)[key, key2])
            if ((uint)k < 128 && Array.IndexOf(HiHatKeys, k) < 0)
            {
                Raw(0xA0 | Channel, k, 127, at);
                Raw(0xA0 | Channel, k, 0, at + plugin.SampleRate / 20); // the cymbal let go again
            }
    }

    public void Raw(int status, int data1, int data2, long at)
    {
        if (_count < Capacity)
            _pending[_count++] = new Pending(at, _sequence++, status, data1, data2);
    }

    // The strip stopped (a seek, a new song): what is queued is dropped; the plug-in lets ringing sounds ring.
    public void Clear() => _count = 0;

    // The strips only queue; the instrument's own channel renders.
    public void Mix(Span<float> stereo, long blockStart, int frames)
    {
    }

    public void Render(Span<float> stereo, long blockStart, int frames)
    {
        for (var done = 0; done < frames;)
        {
            var part = Math.Min(frames - done, VstPlugin.MaxBlock);
            var start = blockStart + done;
            // The messages due in this part, in order (VST3 wants events sorted).
            while (true)
            {
                var first = -1;
                for (var i = 0; i < _count; i++)
                    if (_pending[i].Frame < start + part && (first < 0 || Earlier(_pending[i], _pending[first])))
                        first = i;
                if (first < 0)
                    break;
                var e = _pending[first];
                _pending[first] = _pending[--_count];
                plugin.Event((int)Math.Max(0, e.Frame - start), e.Status, e.Data1, e.Data2);
            }
            if (plugin.Process(_left, _right, part))
                for (var i = 0; i < part; i++)
                {
                    stereo[2 * (done + i)] += _left[i];
                    stereo[2 * (done + i) + 1] += _right[i];
                }
            done += part;
        }
    }

    private static bool Earlier(in Pending a, in Pending b) => a.Frame < b.Frame || a.Frame == b.Frame && a.Sequence < b.Sequence;
}
