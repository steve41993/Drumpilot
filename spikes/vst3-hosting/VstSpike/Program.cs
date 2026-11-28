// Spike #188: a VST3 instrument inside Drumpilot's audio engine. Modes:
//   inproc  <plugin.vst3> [wav]   load time, memory, CPU per 128-frame block, time to first sound, a groove rendered to a WAV
//   outproc <plugin.vst3>         the same plug-in in a child process: round trip of each block through shared memory
//   editor  <plugin.vst3> <png>   the editor in a child window (as Avalonia's NativeControlHost gives one), captured to a PNG
// vsthost.dll (../native) must be next to the exe or on PATH.
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Drumpilot.Audio;
using NAudio.Wave;

const int Rate = 48000, Block = 128;

switch (args.FirstOrDefault())
{
    case "inproc":
        return InProcess(args[1], args.ElementAtOrDefault(2));
    case "outproc":
        return OutOfProcess(args[1]);
    case "server":
        return Server(args[1], args[2]);
    case "editor":
        return Editor(args[1], args[2]);
    default:
        Console.Error.WriteLine("inproc|outproc|editor <plugin.vst3> …");
        return 1;
}

static nint Load(string path)
{
    var error = new StringBuilder(512);
    var handle = Native.vh_load(path, Rate, Block, error, error.Capacity);
    if (handle == 0)
        throw new InvalidOperationException(error.ToString());
    return handle;
}

static double Mb(long bytes) => bytes / 1048576.0;

// A rock groove at 120 bpm: kick, snare, closed hi-hat 8ths; per block its notes (frame in block, key, velocity).
static List<(int Frame, int Key, int Velocity)> Groove(long blockStart)
{
    var notes = new List<(int, int, int)>();
    const int eighth = Rate / 4; // 0.25 s
    for (var f = blockStart; f < blockStart + Block; f++)
        if (f % eighth == 0)
        {
            var step = f / eighth % 8;
            var at = (int)(f - blockStart);
            notes.Add((at, 42, step % 2 == 0 ? 100 : 70));
            if (step is 0 or 3 or 4)
                notes.Add((at, 36, 110));
            if (step is 2 or 6)
                notes.Add((at, 38, 115));
        }
    return notes;
}

static int InProcess(string path, string? wav)
{
    var process = Process.GetCurrentProcess();
    process.Refresh();
    var before = process.PrivateMemorySize64;
    var watch = Stopwatch.StartNew();
    var plugin = Load(path);
    var loaded = watch.Elapsed;
    var name = new StringBuilder(256);
    Native.vh_name(plugin, name, name.Capacity);
    process.Refresh();
    Console.WriteLine($"{name}: loaded in {loaded.TotalSeconds:F2} s, private memory +{Mb(process.PrivateMemorySize64 - before):F0} MB");
    var buses = new StringBuilder(4096);
    Console.WriteLine($"output buses ({Native.vh_buses(plugin, buses, buses.Capacity)}): {buses}");

    // Time to first sound: a snare every 0.5 s until a block is not silent (the plug-in may load samples in the background).
    var left = new float[Block];
    var right = new float[Block];
    long frame = 0;
    watch.Restart();
    var first = TimeSpan.Zero;
    while (watch.Elapsed < TimeSpan.FromSeconds(120))
    {
        if (frame % (Rate / 2) < Block)
            Native.vh_note(plugin, 0, 38, 110);
        Native.vh_process(plugin, left, right, Block);
        frame += Block;
        if (left.Any(s => Math.Abs(s) > 1e-3f))
        {
            first = watch.Elapsed;
            break;
        }
        if (frame % Rate < Block)
        {
            Pump(); // the plug-in's UI-thread work (timers, loader callbacks), as an app's message loop does it
            Thread.Sleep(50); // let a background loader work, as a real-time callback would leave it time
        }
    }
    process.Refresh();
    Console.WriteLine(first == TimeSpan.Zero ? "no sound within 120 s"
        : $"first sound after {first.TotalSeconds:F2} s more ({frame / (double)Rate:F1} s of audio); private memory now +{Mb(process.PrivateMemorySize64 - before):F0} MB");

    // CPU per block: 60 s of the groove, rendered as fast as possible (one 128-frame block is 2.67 ms of real time).
    var times = new List<double>();
    var output = wav is null ? null : new WaveFileWriter(wav, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2));
    for (long start = 0; start < 60L * Rate; start += Block)
    {
        foreach (var (at, key, velocity) in Groove(start))
            Native.vh_note(plugin, at, key, velocity);
        var t = Stopwatch.GetTimestamp();
        Native.vh_process(plugin, left, right, Block);
        times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        if (output is not null && start < 8L * Rate)
            for (var i = 0; i < Block; i++)
            {
                output.WriteSample(left[i]);
                output.WriteSample(right[i]);
            }
    }
    output?.Dispose();
    Report("in-process block", times);

    // Inside Drumpilot's engine: the plug-in as a mixer source on its own channel, rendered as the driver callback would.
    var engine = new AudioEngine(Rate);
    var source = new PluginSource(plugin);
    engine.Mixer.Add("VST", source);
    var buffer = new float[Block * 2];
    times.Clear();
    for (var i = 0; i < 2000; i++)
    {
        source.Hit(i % 94 == 0 ? 38 : -1);
        var t = Stopwatch.GetTimestamp();
        engine.Read(buffer);
        times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }
    Report("engine.Read with the plug-in", times);
    Native.vh_unload(plugin);
    return 0;
}

static void Pump()
{
    while (Native.PeekMessageW(out var msg, 0, 0, 0, 1))
    {
        Native.TranslateMessage(ref msg);
        Native.DispatchMessageW(ref msg);
    }
}

static void Report(string what, List<double> ms)
{
    var sorted = ms.Order().ToList();
    double At(double q) => sorted[(int)Math.Min(sorted.Count - 1, q * sorted.Count)];
    Console.WriteLine($"{what}: mean {ms.Average():F3} ms, median {At(0.5):F3}, p99 {At(0.99):F3}, p99.9 {At(0.999):F3}, max {sorted[^1]:F3} " +
        $"(budget {1000.0 * Block / Rate:F2} ms; {sorted.Count(t => t > 1000.0 * Block / Rate)} of {ms.Count} over)");
}

// Shared memory layout: [0] int frames, [4] int notes, [8..] notes (3 ints each, at most 64), [1024..] left, then right.
static int OutOfProcess(string path)
{
    var id = Guid.NewGuid().ToString("N");
    using var memory = MemoryMappedFile.CreateNew($"vstspike-{id}", 1024 + 2 * 4 * Block);
    using var view = memory.CreateViewAccessor();
    using var request = new EventWaitHandle(false, EventResetMode.AutoReset, $"vstspike-{id}-req");
    using var response = new EventWaitHandle(false, EventResetMode.AutoReset, $"vstspike-{id}-res");
    var watch = Stopwatch.StartNew();
    using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["server", path, id]) { UseShellExecute = false })!;
    if (!response.WaitOne(TimeSpan.FromMinutes(2)))
    {
        Console.WriteLine("The server did not start.");
        return 1;
    }
    Console.WriteLine($"server ready after {watch.Elapsed.TotalSeconds:F2} s, its private memory {Mb(child.PrivateMemorySize64):F0} MB");

    var times = new List<double>();
    var hops = new List<double>();
    var left = new float[Block];
    var missed = 0;
    for (long start = 0; start < 60L * Rate; start += Block)
    {
        var notes = Groove(start);
        view.Write(0, Block);
        view.Write(4, notes.Count);
        for (var n = 0; n < notes.Count; n++)
        {
            view.Write(8 + n * 12, notes[n].Frame);
            view.Write(12 + n * 12, notes[n].Key);
            view.Write(16 + n * 12, notes[n].Velocity);
        }
        var t = Stopwatch.GetTimestamp();
        request.Set();
        // A real callback cannot wait long: one block's time, then silence.
        if (!response.WaitOne(TimeSpan.FromMilliseconds(1000.0 * Block / Rate)))
        {
            missed++;
            response.WaitOne(); // the spike waits anyway to keep the server in step
        }
        times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        view.ReadArray(1024, left, 0, Block);
        hops.Add(view.ReadDouble(1016)); // the server's own processing time
    }
    view.Write(0, -1);
    request.Set();
    child.WaitForExit(5000);
    Report("out-of-process round trip", times);
    Report("  of it in the plug-in", hops);
    Console.WriteLine($"  blocks late (> one block): {missed}");

    // Crash isolation: kill the server; the caller notices on the next block and goes on.
    using var victim = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["server", path, id]) { UseShellExecute = false })!;
    response.WaitOne(TimeSpan.FromMinutes(2));
    victim.Kill();
    request.Set();
    Console.WriteLine($"after a server crash: answer {(response.WaitOne(50) ? "yes" : "no")} – the host plays silence and can restart it");
    return 0;
}

static int Server(string path, string id)
{
    var plugin = Load(path);
    using var memory = MemoryMappedFile.OpenExisting($"vstspike-{id}");
    using var view = memory.CreateViewAccessor();
    using var request = EventWaitHandle.OpenExisting($"vstspike-{id}-req");
    using var response = EventWaitHandle.OpenExisting($"vstspike-{id}-res");
    var left = new float[Block];
    var right = new float[Block];
    // Warm up until the kit sounds, like the in-process run.
    for (var i = 0; i < 20000; i++)
    {
        if (i % 188 == 0)
            Native.vh_note(plugin, 0, 38, 110);
        Native.vh_process(plugin, left, right, Block);
        if (left.Any(s => Math.Abs(s) > 1e-3f))
            break;
        if (i % 375 == 0)
        {
            Pump();
            Thread.Sleep(50);
        }
    }
    Thread.CurrentThread.Priority = ThreadPriority.Highest;
    response.Set();
    while (request.WaitOne())
    {
        var frames = view.ReadInt32(0);
        if (frames < 0)
            break;
        var count = view.ReadInt32(4);
        for (var n = 0; n < count; n++)
            Native.vh_note(plugin, view.ReadInt32(8 + n * 12), view.ReadInt32(12 + n * 12), view.ReadInt32(16 + n * 12));
        var t = Stopwatch.GetTimestamp();
        Native.vh_process(plugin, left, right, frames);
        view.Write(1016, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        view.WriteArray(1024, left, 0, frames);
        view.WriteArray(1024 + 4 * Block, right, 0, frames);
        response.Set();
    }
    Native.vh_unload(plugin);
    return 0;
}

static int Editor(string path, string png)
{
    var plugin = Load(path);
    // A top-level window with a child, as Avalonia's NativeControlHost provides one; the editor goes into the child.
    var top = Native.CreateWindowExW(0, "STATIC", "VST editor spike", 0x10CF0000 /* WS_OVERLAPPEDWINDOW | WS_VISIBLE */, 100, 100, 900, 700, 0, 0, 0, 0);
    var child = Native.CreateWindowExW(0, "STATIC", "", 0x50000000 /* WS_CHILD | WS_VISIBLE */, 0, 0, 900, 700, top, 0, 0, 0);
    var watch = Stopwatch.StartNew();
    if (Native.vh_editor_open(plugin, child, out var width, out var height) == 0)
    {
        Console.WriteLine("The plug-in has no HWND editor.");
        return 1;
    }
    Console.WriteLine($"editor {width}×{height} opened in {watch.Elapsed.TotalSeconds:F2} s");
    Native.SetWindowPos(child, 0, 0, 0, width, height, 0x0016);
    Native.SetWindowPos(top, 0, 0, 0, width + 16, height + 39, 0x0016);
    // Pump messages a while so it draws (an Avalonia app pumps them anyway).
    var left = new float[Block];
    var right = new float[Block];
    while (watch.Elapsed < TimeSpan.FromSeconds(8))
    {
        while (Native.PeekMessageW(out var msg, 0, 0, 0, 1))
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }
        Native.vh_process(plugin, left, right, Block); // audio keeps running beside the editor
        Thread.Sleep(2);
    }
    Console.WriteLine(Native.vh_capture(top, png) != 0 ? $"captured {png}" : "capture failed");
    Native.vh_editor_close(plugin);
    Native.DestroyWindow(top);
    Native.vh_unload(plugin);
    return 0;
}

// The plug-in as a mixer source: hits are queued for the next block (one block of latency, as in KitSampler).
sealed class PluginSource(nint plugin) : IMixerSource
{
    private readonly float[] _left = new float[2048];
    private readonly float[] _right = new float[2048];
    private volatile int _pending = -1;

    public void Hit(int key)
    {
        if (key >= 0)
            _pending = key;
    }

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        if (Interlocked.Exchange(ref _pending, -1) is var key and >= 0)
            Native.vh_note(plugin, 0, key, 110);
        Native.vh_process(plugin, _left, _right, block.Frames);
        for (var i = 0; i < block.Frames; i++)
        {
            stereo[2 * i] += _left[i];
            stereo[2 * i + 1] += _right[i];
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
struct Msg
{
    public nint Hwnd;
    public uint Message;
    public nint WParam;
    public nint LParam;
    public uint Time;
    public int X;
    public int Y;
}

static partial class Native
{
    [DllImport("vsthost.dll", CharSet = CharSet.Ansi)]
    public static extern nint vh_load(string path, double sampleRate, int maxBlock, StringBuilder error, int errorLength);

    [DllImport("vsthost.dll", CharSet = CharSet.Ansi)]
    public static extern int vh_name(nint handle, StringBuilder name, int length);

    [DllImport("vsthost.dll", CharSet = CharSet.Ansi)]
    public static extern int vh_buses(nint handle, StringBuilder text, int length);

    [DllImport("vsthost.dll")]
    public static extern void vh_note(nint handle, int frame, int key, int velocity);

    [DllImport("vsthost.dll")]
    public static extern int vh_process(nint handle, float[] left, float[] right, int frames);

    [DllImport("vsthost.dll")]
    public static extern int vh_editor_open(nint handle, nint parent, out int width, out int height);

    [DllImport("vsthost.dll")]
    public static extern void vh_editor_close(nint handle);

    [DllImport("vsthost.dll", CharSet = CharSet.Unicode)]
    public static extern int vh_capture(nint window, string path);

    [DllImport("vsthost.dll")]
    public static extern void vh_unload(nint handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint CreateWindowExW(int exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent,
        nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);

    [DllImport("user32.dll")]
    public static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    public static extern bool PeekMessageW(out Msg msg, nint hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    public static extern nint DispatchMessageW(ref Msg msg);
}
