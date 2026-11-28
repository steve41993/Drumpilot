// Spike #6: MIDI input timestamps and jitter, plus a dump of what the drum module actually sends.
// Usage: MidiTiming --list
//        MidiTiming --api winmm|winrt [--port Alesis] [--seconds 90]
// While capturing, hit every pad and zone (head, rim, cross-stick, bow/bell/edge, chokes, hi-hat pedal open/closed).
using System.Diagnostics;
using System.Globalization;
using System.Text;
using NAudio.Midi;
using Windows.Devices.Enumeration;
using Windows.Devices.Midi;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
string? Value(string key) => Array.IndexOf(args, key) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
var api = Value("--api") ?? "winmm";
// Default: the virtual splitter port reserved for Drumpilot. Never open the direct device port by default:
// WinMM ports are exclusive and the owner's splitter (Beatlii, Superior Drummer) would lose MIDI.
var portFilter = Value("--port") ?? "Alesis 3";
var seconds = int.Parse(Value("--seconds") ?? "90");

var winmm = Enumerable.Range(0, MidiIn.NumberOfDevices).Select(i => (Index: i, Name: MidiIn.DeviceInfo(i).ProductName)).ToList();
var winrt = await DeviceInformation.FindAllAsync(MidiInPort.GetDeviceSelector());
Console.WriteLine("WinMM inputs: " + string.Join(" | ", winmm.Select(d => $"{d.Index}: {d.Name}")));
Console.WriteLine("WinRT inputs: " + string.Join(" | ", winrt.Select(d => d.Name)));
if (args.Contains("--list")) return;

var events = new List<Captured>(capacity: 100_000);
var started = Stopwatch.GetTimestamp();
double NowMs() => (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
var disposables = new List<IDisposable>();

if (api == "winmm")
{
    foreach (var (index, name) in winmm.Where(d => d.Name.Contains(portFilter, StringComparison.OrdinalIgnoreCase)))
    {
        MidiIn input;
        try
        {
            input = new MidiIn(index);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"could not open WinMM '{name}' (in use by another app?): {ex.Message}");
            continue;
        }
        input.MessageReceived += (_, e) =>
        {
            var arrival = NowMs();
            var raw = e.RawMessage;
            lock (events) events.Add(new Captured(name, arrival, e.Timestamp.TotalMilliseconds, (byte)(raw & 0xFF), (byte)((raw >> 8) & 0x7F), (byte)((raw >> 16) & 0x7F)));
        };
        input.ErrorReceived += (_, e) => Console.WriteLine($"error on {name}: {e.RawMessage:X}");
        input.Start(); // WinMM timestamps are ms since Start()
        disposables.Add(input);
        Console.WriteLine($"capturing WinMM '{name}'");
    }
}
else
{
    foreach (var info in winrt.Where(d => d.Name.Contains(portFilter, StringComparison.OrdinalIgnoreCase)))
    {
        var port = await MidiInPort.FromIdAsync(info.Id);
        if (port is null)
        {
            Console.WriteLine($"could not open WinRT '{info.Name}' (in use by another app?)");
            continue;
        }
        var name = info.Name;
        port.MessageReceived += (_, a) =>
        {
            var arrival = NowMs();
            var data = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(a.Message.RawData);
            lock (events) events.Add(new Captured(name, arrival, a.Message.Timestamp.TotalMilliseconds,
                data.Length > 0 ? data[0] : (byte)0, data.Length > 1 ? data[1] : (byte)0, data.Length > 2 ? data[2] : (byte)0));
        };
        disposables.Add(port);
        Console.WriteLine($"capturing WinRT '{name}'");
    }
}

if (disposables.Count == 0)
{
    Console.WriteLine($"no input matching '{portFilter}'");
    return;
}

Console.WriteLine($"Recording for {seconds} s. Hit every pad and zone now (also chokes and the hi-hat pedal)...");
for (var s = seconds; s > 0; s -= 10)
{
    Thread.Sleep(TimeSpan.FromSeconds(Math.Min(10, s)));
    lock (events) Console.WriteLine($"  {s - Math.Min(10, s)} s left, {events.Count} messages");
}
disposables.ForEach(d => d.Dispose());

List<Captured> all;
lock (events) all = [.. events];
var report = Report(api, all);
Console.WriteLine(report);
var outDir = AppContext.BaseDirectory;
File.WriteAllText(Path.Combine(outDir, $"capture-{api}.md"), report);
File.WriteAllLines(Path.Combine(outDir, $"capture-{api}.csv"),
    all.Select(e => $"{e.Port},{e.ArrivalMs:0.000},{e.ApiMs:0.000},{e.Status:X2},{e.Data1},{e.Data2}").Prepend("port,arrival_ms,api_ms,status,data1,data2"));
Console.WriteLine($"written: {Path.Combine(outDir, $"capture-{api}.md")} (+ .csv)");

static string Report(string api, List<Captured> all)
{
    var sb = new StringBuilder();
    sb.AppendLine($"# MIDI capture ({api}, {DateTime.Now:yyyy-MM-dd HH:mm})");
    sb.AppendLine();
    sb.AppendLine($"{all.Count} messages.");
    sb.AppendLine();
    sb.AppendLine("## Messages per port and type");
    sb.AppendLine("| Port | Type | Ch | Number | Count | Value min–max |");
    sb.AppendLine("|---|---|---|---|---|---|");
    foreach (var g in all.Where(e => e.Status < 0xF0)
                 .GroupBy(e => (e.Port, Type: e.Status & 0xF0, Ch: (e.Status & 0x0F) + 1, Number: e.Data1))
                 .OrderBy(g => g.Key.Port).ThenBy(g => g.Key.Type).ThenBy(g => g.Key.Number))
    {
        var type = g.Key.Type switch
        {
            0x90 => "Note on", 0x80 => "Note off", 0xA0 => "Poly aftertouch", 0xB0 => "CC", 0xC0 => "Program", 0xD0 => "Ch. pressure", 0xE0 => "Pitch bend", _ => $"0x{g.Key.Type:X2}",
        };
        var values = g.Select(e => (int)e.Data2).ToList();
        sb.AppendLine($"| {g.Key.Port} | {type} | {g.Key.Ch} | {g.Key.Number} | {g.Count()} | {values.Min()}–{values.Max()} |");
    }
    var system = all.Where(e => e.Status >= 0xF0).GroupBy(e => e.Status).Select(g => $"0x{g.Key:X2}×{g.Count()}").ToList();
    if (system.Count > 0) sb.AppendLine($"\nSystem messages: {string.Join(", ", system)}");

    sb.AppendLine();
    sb.AppendLine("## Timestamps");
    var notes = all.Where(e => (e.Status & 0xF0) == 0x90 && e.Data2 > 0).ToList();
    if (notes.Count >= 5)
    {
        // Delivery jitter: arrival (QPC) minus API timestamp, after removing the constant offset.
        foreach (var port in notes.GroupBy(n => n.Port))
        {
            var d = port.Select(n => n.ArrivalMs - n.ApiMs).ToList();
            var mean = d.Average();
            var sd = Math.Sqrt(d.Sum(x => (x - mean) * (x - mean)) / d.Count);
            var fractions = port.Select(n => n.ApiMs - Math.Floor(n.ApiMs)).Distinct().Count();
            sb.AppendLine($"- {port.Key}: arrival − API timestamp: SD **{sd:0.000} ms**, range {d.Min() - mean:0.000} … {d.Max() - mean:+0.000} ms; " +
                          $"API timestamp resolution: {(fractions <= 1 ? "whole milliseconds" : "sub-millisecond")}");
        }
        // Chords: notes within 3 ms of each other show how the module serialises simultaneous hits.
        var gaps = notes.Zip(notes.Skip(1), (a, b) => b.ArrivalMs - a.ArrivalMs).Where(g => g < 3).ToList();
        if (gaps.Count > 0)
            sb.AppendLine($"- Near-simultaneous notes (< 3 ms apart): {gaps.Count}, mean gap {gaps.Average():0.000} ms, max {gaps.Max():0.000} ms");
    }
    else sb.AppendLine("Not enough note-on messages for timing statistics.");
    return sb.ToString();
}

internal sealed record Captured(string Port, double ArrivalMs, double ApiMs, byte Status, byte Data1, byte Data2);
