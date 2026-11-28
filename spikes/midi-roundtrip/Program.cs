// Spike #132: can a MIDI round trip (out to the module and back) estimate the MIDI input latency?
// Usage: MidiRoundTrip --list
//        MidiRoundTrip --in Crimson --out Crimson [--mode sysex|note|sensing] [--pings 20] [--gap 150]
//   sysex:   Universal Identity Request F0 7E 7F 06 01 F7, the module answers F0 7E <id> 06 02 … F7 (firmware in the loop)
//   note:    a quiet Note On on channel 10; comes back only if the module echoes / soft-thrus its MIDI input
//   sensing: Active Sensing FE; comes back only with a thru
// WinMM ports are exclusive: close any splitter or app that has the module's ports open first.
using System.Diagnostics;
using System.Globalization;
using NAudio.Midi;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
string? Value(string key) => Array.IndexOf(args, key) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

var inputs = Enumerable.Range(0, MidiIn.NumberOfDevices).Select(i => (Index: i, Name: MidiIn.DeviceInfo(i).ProductName)).ToList();
var outputs = Enumerable.Range(0, MidiOut.NumberOfDevices).Select(i => (Index: i, Name: MidiOut.DeviceInfo(i).ProductName)).ToList();
Console.WriteLine("Inputs:  " + string.Join(" | ", inputs.Select(d => $"{d.Index}: {d.Name}")));
Console.WriteLine("Outputs: " + string.Join(" | ", outputs.Select(d => $"{d.Index}: {d.Name}")));
if (args.Contains("--list"))
    return 0;

var inFilter = Value("--in") ?? "Crimson";
var outFilter = Value("--out") ?? "Crimson";
var mode = Value("--mode") ?? "sysex";
var pings = int.Parse(Value("--pings") ?? "20");
var gapMs = int.Parse(Value("--gap") ?? "150");
var inPort = inputs.FirstOrDefault(d => d.Name.Contains(inFilter, StringComparison.OrdinalIgnoreCase));
var outPort = outputs.FirstOrDefault(d => d.Name.Contains(outFilter, StringComparison.OrdinalIgnoreCase));
if (inPort.Name is null || outPort.Name is null)
{
    Console.WriteLine($"No input matching '{inFilter}' or output matching '{outFilter}'.");
    return 1;
}

Console.WriteLine($"Mode {mode}, {pings} pings, {gapMs} ms apart, in '{inPort.Name}', out '{outPort.Name}'");
using var midiIn = new MidiIn(inPort.Index);
using var midiOut = new MidiOut(outPort.Index);
var clock = Stopwatch.StartNew();
double Now() => clock.Elapsed.TotalMilliseconds;
var replies = new List<(double At, string What)>();
var gate = new object();

midiIn.MessageReceived += (_, e) =>
{
    var now = Now();
    if (e.RawMessage is 0xF8) // timing clock is noise here
        return;
    lock (gate) replies.Add((now, $"short {e.RawMessage:X6}"));
};
midiIn.SysexMessageReceived += (_, e) =>
{
    var now = Now();
    lock (gate) replies.Add((now, "sysex " + Convert.ToHexString(e.SysexBytes)));
};
midiIn.ErrorReceived += (_, e) => { lock (gate) replies.Add((Now(), $"error {e.RawMessage:X6}")); };
midiIn.Start();

// --mode listen: only shows what arrives on the input (hit some pads), to prove the port works.
if (mode == "listen")
{
    Thread.Sleep(int.Parse(Value("--seconds") ?? "15") * 1000);
    midiIn.Stop();
    lock (gate)
    {
        Console.WriteLine($"{replies.Count} messages arrived");
        foreach (var r in replies.Take(10))
            Console.WriteLine($"  {r.At,9:F1} ms  {Shorten(r.What)}");
    }
    return 0;
}

var samples = new List<double>();
var unanswered = 0;
var identity = new byte[] { 0xF0, 0x7E, 0x7F, 0x06, 0x01, 0xF7 };
for (var n = 0; n < pings; n++)
{
    lock (gate) replies.Clear();
    var sent = Now();
    switch (mode)
    {
        case "sysex": midiOut.SendBuffer(identity); break;
        case "note": midiOut.Send(MidiMessage.StartNote(37, 1, 10).RawData); break; // cross-stick, velocity 1
        case "sensing": midiOut.Send(0xFE); break;
        default: throw new ArgumentException("mode: sysex, note or sensing");
    }
    // Wait for the answer (up to 500 ms), then the gap.
    (double At, string What)? answer = null;
    while (Now() - sent < 500 && answer is null)
    {
        lock (gate)
            answer = replies.Cast<(double, string)?>().FirstOrDefault(r => mode switch
            {
                "sysex" => r!.Value.Item2.StartsWith("sysex F07E", StringComparison.Ordinal) && r.Value.Item2.Contains("0602", StringComparison.Ordinal),
                "note" => r!.Value.Item2.StartsWith("short", StringComparison.Ordinal),
                _ => r!.Value.Item2 == "short 0000FE",
            });
        if (answer is null)
            Thread.Sleep(0);
    }
    if (mode == "note")
        midiOut.Send(MidiMessage.StopNote(37, 0, 10).RawData);
    if (answer is { } a)
    {
        samples.Add(a.At - sent);
        Console.WriteLine($"ping {n + 1,2}: {a.At - sent,7:F2} ms  {Shorten(a.What)}");
    }
    else
    {
        unanswered++;
        string[] seen;
        lock (gate) seen = replies.Select(r => r.What).Take(3).ToArray();
        Console.WriteLine($"ping {n + 1,2}: no answer{(seen.Length > 0 ? " (got: " + string.Join("; ", seen.Select(Shorten)) + ")" : "")}");
    }
    Thread.Sleep(gapMs);
}
midiIn.Stop();

Console.WriteLine();
if (samples.Count == 0)
{
    Console.WriteLine($"No answers to {pings} pings.");
    return 0;
}
var mean = samples.Average();
var sd = Math.Sqrt(samples.Sum(s => (s - mean) * (s - mean)) / samples.Count);
var sorted = samples.Order().ToList();
Console.WriteLine($"Round trip over {samples.Count} answers ({unanswered} unanswered): min {sorted[0]:F2}  median {sorted[sorted.Count / 2]:F2}  " +
                  $"mean {mean:F2}  max {sorted[^1]:F2}  SD {sd:F2} ms  -> one way ≈ {mean / 2:F2} ms");
return 0;

static string Shorten(string s) => s.Length > 60 ? s[..60] + "…" : s;
