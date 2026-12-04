using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Drumpilot.App.Dev;

/// <summary>
/// #225: what the process allocates, by type, sampled by the runtime's own allocation events (one about every 100 KB of a type),
/// and how much of it the UI thread allocates. #226: every garbage collection with its pause, what survived it and which roots kept
/// that alive (a pause that grows over a song shows what piles up). <c>get_audio_state</c> reports the window since its previous
/// call, so two calls show what a part of a song costs. Only with the dev bridge.
/// </summary>
internal sealed class DevAllocations : EventListener
{
    // Event ids of the runtime's GC events (keyword 0x1).
    private const int GcStart = 1, GcHeapStats = 4, GcRestartEnd = 3, AllocationTick = 10, GcSuspendBegin = 9, GcMarkWithType = 202;
    private const EventKeywords GcKeyword = (EventKeywords)0x1;
    private const int KeptCollections = 400;

    // The runtime's root kinds of GCMarkWithType: what kept the survivors alive ("Older" = references from older generations, the
    // card table: old objects that were given young ones).
    private static readonly string[] RootKinds = ["Stack", "FinalizeQueue", "Handles", "Older", "SizedRef", "Overflow", "DependentHandles", "NewFinalizeQueue", "Steal", "Background"];

    private readonly object _gate = new();
    private Dictionary<string, (long Bytes, int Samples)> _types = [];
    private long _uiBytes, _allBytes;
    private long _since = Stopwatch.GetTimestamp();
    private long _frames = Views.PlayPageView.FrameCount;
    private readonly uint _uiThread = GetCurrentThreadId(); // made on the UI thread (Install)
    private readonly Queue<Collection> _collections = new();
    private Collection? _current;
    private DateTime _suspended;

    /// <summary>The sampler of the dev bridge; null until <see cref="Install"/>.</summary>
    public static DevAllocations? Current { get; private set; }

    /// <summary>Starts sampling; call it on the UI thread.</summary>
    public static void Install() => Current ??= new DevAllocations();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private sealed class Collection
    {
        public long Number;
        public int Generation;
        public string Reason = "";
        public double PauseMs;
        public long Gen0, Gen1, Gen2, Loh, Poh, Promoted0, Promoted1, Pinned, Handles;
        public readonly long[] MarkedBy = new long[RootKinds.Length];
        public DateTime At;
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, GcKeyword);
    }

    private static long Long(EventWrittenEventArgs e, string name) =>
        e.PayloadNames is { } names && names.IndexOf(name) is >= 0 and var i && e.Payload?[i] is { } value
            ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : 0;

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        switch (e.EventId)
        {
            case AllocationTick:
                Allocated(e);
                return;
            case GcSuspendBegin:
                lock (_gate)
                    _suspended = e.TimeStamp;
                return;
            case GcStart:
                lock (_gate)
                    _current = new Collection
                    {
                        Number = Long(e, "Count"),
                        Generation = (int)Long(e, "Depth"),
                        Reason = Long(e, "Reason") switch { 0 => "SmallAlloc", 1 => "Induced", 2 => "LowMemory", 3 => "Empty", 4 => "LargeAlloc", 5 => "OutOfSpaceSOH", 6 => "OutOfSpaceLOH", 7 => "InducedNotForced", 8 => "Internal", 9 => "InducedLowMemory", var r => r.ToString(CultureInfo.InvariantCulture) },
                        At = e.TimeStamp,
                    };
                return;
            case GcMarkWithType:
                lock (_gate)
                    if (_current is { } c && Long(e, "Type") is var kind && kind >= 0 && kind < RootKinds.Length)
                        c.MarkedBy[kind] += Long(e, "Bytes");
                return;
            case GcHeapStats:
                lock (_gate)
                    if (_current is { } c)
                    {
                        (c.Gen0, c.Gen1, c.Gen2, c.Loh, c.Poh) = (Long(e, "GenerationSize0"), Long(e, "GenerationSize1"), Long(e, "GenerationSize2"),
                            Long(e, "GenerationSize3"), Long(e, "GenerationSize4"));
                        (c.Promoted0, c.Promoted1) = (Long(e, "TotalPromotedSize0"), Long(e, "TotalPromotedSize1"));
                        (c.Pinned, c.Handles) = (Long(e, "PinnedObjectCount"), Long(e, "GCHandleCount"));
                    }
                return;
            case GcRestartEnd:
                lock (_gate)
                    if (_current is { } c)
                    {
                        c.PauseMs = (e.TimeStamp - (_suspended == default ? c.At : _suspended)).TotalMilliseconds;
                        _collections.Enqueue(c);
                        while (_collections.Count > KeptCollections)
                            _collections.Dequeue();
                        _current = null;
                    }
                return;
        }
    }

    private void Allocated(EventWrittenEventArgs e)
    {
        if (e.Payload is not { } payload || e.PayloadNames is not { } names)
            return;
        var type = payload[names.IndexOf("TypeName")] as string ?? "?";
        var bytes = names.Contains("AllocationAmount64") ? Long(e, "AllocationAmount64") : 100_000;
        lock (_gate)
        {
            var (sum, samples) = _types.GetValueOrDefault(type);
            _types[type] = (sum + bytes, samples + 1);
            _allBytes += bytes;
            if (e.OSThreadId == _uiThread)
                _uiBytes += bytes;
        }
    }

    /// <summary>The window since the previous call: its length, the share of the UI thread, the types that allocated most, and the
    /// collections in it.</summary>
    public object TakeWindow(int top = 12)
    {
        Dictionary<string, (long Bytes, int Samples)> types;
        long ui, all, since, frames;
        Collection[] collections;
        lock (_gate)
        {
            (types, ui, all, since, frames) = (_types, _uiBytes, _allBytes, _since, _frames);
            _frames = Views.PlayPageView.FrameCount;
            collections = [.. _collections];
            _collections.Clear();
            _types = [];
            _uiBytes = _allBytes = 0;
            _since = Stopwatch.GetTimestamp();
        }
        var seconds = Stopwatch.GetElapsedTime(since).TotalSeconds;
        static double Mb(long bytes) => Math.Round(bytes / 1e6, 2);
        static object Roots(IEnumerable<Collection> cs) => RootKinds.Select((kind, i) => (kind, kb: Math.Round(cs.Average(c => c.MarkedBy[i]) / 1e3)))
            .Where(r => r.kb > 0).ToDictionary(r => r.kind, r => r.kb);
        return new
        {
            Seconds = Math.Round(seconds, 1),
            SampledMbPerSecond = seconds > 0 ? Math.Round(all / 1e6 / seconds, 2) : 0,
            UiThreadShare = all > 0 ? Math.Round((double)ui / all, 2) : 0,
            // #226: frames of the play view per second (the display's refresh rate while it plays; more would be a second frame loop).
            PlayFramesPerSecond = seconds > 0 ? Math.Round((Views.PlayPageView.FrameCount - frames) / seconds) : 0,
            Types = types.OrderByDescending(t => t.Value.Bytes).Take(top)
                .Select(t => new { Type = t.Key, Mb = Math.Round(t.Value.Bytes / 1e6, 1), t.Value.Samples }),
            // #226: per generation the collections, their pauses, what survived (KB) and the roots that kept it (KB, average).
            Collections = collections.GroupBy(c => c.Generation).OrderBy(g => g.Key).Select(g => new
            {
                Generation = g.Key,
                Count = g.Count(),
                AvgPauseMs = Math.Round(g.Average(c => c.PauseMs), 2),
                MaxPauseMs = Math.Round(g.Max(c => c.PauseMs), 2),
                AvgPromotedKb = Math.Round(g.Average(c => c.Promoted0 + c.Promoted1) / 1e3),
                MarkedByKb = Roots(g),
                Reasons = g.GroupBy(c => c.Reason).ToDictionary(r => r.Key, r => r.Count()),
            }),
            // The last ones in full, to see the trend over a song.
            LatestCollections = collections.TakeLast(30).Select(c => new
            {
                c.Number, c.Generation, c.Reason, PauseMs = Math.Round(c.PauseMs, 2),
                PromotedKb = Math.Round((c.Promoted0 + c.Promoted1) / 1e3),
                Gen0Mb = Mb(c.Gen0), Gen1Mb = Mb(c.Gen1), Gen2Mb = Mb(c.Gen2), LohMb = Mb(c.Loh), PohMb = Mb(c.Poh),
                c.Pinned, c.Handles,
                MarkedByKb = RootKinds.Select((kind, i) => (kind, kb: Math.Round(c.MarkedBy[i] / 1e3))).Where(r => r.kb > 0).ToDictionary(r => r.kind, r => r.kb),
            }),
        };
    }
}
