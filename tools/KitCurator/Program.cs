using System.Globalization;
using System.Text;
using Drumpilot.Audio;
using NAudio.MediaFoundation;
using NAudio.Wave;

// Makes Drumpilot's bundled sample kit (#86) from the Naked Drums SFZ kit (Wilkinson Audio, SFZ by kinwie, CC BY 4.0):
// its General MIDI preset (direct and overhead microphones) is mixed per strike with SfzKit, every velocity layer and a few
// round-robin variants are kept, tails are shortened, and each sound is written as FLAC beside a plain SFZ file Drumpilot reads.
//
//   dotnet run --project tools/KitCurator -- "<Naked Drums>/User/Naked Drums GM.sfz" src/Drumpilot.App/Kits/NakedDrums

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: KitCurator <Naked Drums GM.sfz> <output folder>");
    return 1;
}
const int Rate = 44100;
var source = args[0];
var output = Path.GetFullPath(args[1]);

// Per General MIDI key Drumpilot plays: the kit's key, how long it rings (s), round-robin variants kept, a level trim (dB).
var pieces = new (int Key, int From, double Seconds, int Variants, float TrimDb, string Name)[]
{
    (36, 36, 1.2, 3, 0, "kick"),
    (37, 37, 0.8, 3, 0, "sidestick"),
    (38, 38, 1.2, 3, 0, "snare"),
    (50, 48, 1.6, 2, 0, "tom1"), // the kit's five toms (10" … 16") on Drumpilot's five
    (48, 47, 1.6, 2, 0, "tom2"),
    (47, 45, 1.8, 2, 0, "tom3"),
    (43, 43, 1.8, 2, 0, "floortom"),
    (41, 41, 2.0, 2, 0, "tom4"),
    (42, 54, 0.8, 3, 4, "hihat-closed"),
    (44, 44, 0.6, 3, 6, "hihat-pedal"),
    (46, 46, 2.5, 2, 4, "hihat-open"),
    (49, 49, 3.5, 2, 0, "crash1"),
    (57, 57, 3.5, 2, 0, "crash2"),
    (51, 51, 3.0, 2, 2, "ride"),
    (53, 53, 3.0, 2, 2, "ride-bell"),
    (52, 52, 3.0, 2, 0, "china"),
    (55, 55, 2.5, 2, 0, "splash"),
};
// Keys that play another key's sounds: the second kick, the snare's rim (the kit has none: the snare), the ride's edge.
var aliases = new (int Key, int To)[] { (35, 36), (40, 38), (59, 51) };

Console.WriteLine($"Loading {source} …");
var kit = SfzKit.Load(source, Rate, pieces.Select(p => p.From));
MediaFoundationApi.Startup();
var samples = Path.Combine(output, "samples");
if (Directory.Exists(samples))
    Directory.Delete(samples, true);
Directory.CreateDirectory(samples);

// One gain for the whole kit: its loudest sound (after the trims) peaks at −1 dBFS.
var peak = pieces.Max(p => kit.Keys[p.From].Max(l => l.Stereo.Max(Math.Abs)) * MathF.Pow(10, p.TrimDb / 20));
var master = MathF.Pow(10, -1f / 20) / peak;

var sfz = new StringBuilder();
sfz.AppendLine("// Drumpilot's built-in kit, made from Naked Drums by Wilkinson Audio (SFZ version by kinwie), CC BY 4.0.");
sfz.AppendLine("// Direct and overhead microphones mixed, a few round robins per velocity layer, tails shortened. See LICENSE.txt.");
sfz.AppendLine("<control> default_path=samples/");
var groups = new Dictionary<int, List<string>>();
long bytes = 0;
foreach (var piece in pieces)
{
    var layers = kit.Keys[piece.From];
    var lines = new List<string>();
    var lovel = 1;
    var layer = 0;
    foreach (var strength in layers.GroupBy(l => l.Velocity).OrderBy(g => g.Key))
    {
        layer++;
        var variants = strength.Take(piece.Variants).ToList();
        lines.Add($"<group> lovel={lovel} hivel={strength.Key} seq_length={variants.Count}");
        for (var v = 0; v < variants.Count; v++)
        {
            var name = $"{piece.Name}-v{layer}-{v + 1}.flac";
            var sound = Shorten(variants[v].Stereo, piece.Seconds, master * MathF.Pow(10, piece.TrimDb / 20));
            bytes += Flac(sound, Path.Combine(samples, name));
            lines.Add($"<region> seq_position={v + 1} sample={name}");
        }
        lovel = strength.Key + 1;
    }
    groups[piece.Key] = lines;
    Console.WriteLine($"{piece.Key} {piece.Name}: {layer} layers");
}
foreach (var (key, lines) in groups.OrderBy(g => g.Key))
    Write(key, lines);
foreach (var (key, to) in aliases)
    Write(key, groups[to]);
File.WriteAllText(Path.Combine(output, "Naked Drums.sfz"), sfz.ToString());
Console.WriteLine($"{bytes / 1e6:F1} MB of samples, master gain {20 * Math.Log10(master):F1} dB");
return 0;

void Write(int key, List<string> lines)
{
    sfz.AppendLine();
    sfz.AppendLine(CultureInfo.InvariantCulture, $"<master> key={key}");
    foreach (var line in lines)
        sfz.AppendLine(line);
}

// At most `seconds` long, the last third faded out, scaled; 16-bit range.
static float[] Shorten(float[] stereo, double seconds, float gain)
{
    var frames = Math.Min(stereo.Length / 2, (int)(seconds * Rate));
    var fade = frames / 3;
    var result = new float[frames * 2];
    for (var i = 0; i < frames; i++)
    {
        var g = gain;
        if (i >= frames - fade && stereo.Length / 2 > frames)
            g *= MathF.Pow((frames - i) / (float)fade, 2);
        result[2 * i] = Math.Clamp(stereo[2 * i] * g, -1f, 1f);
        result[2 * i + 1] = Math.Clamp(stereo[2 * i + 1] * g, -1f, 1f);
    }
    return result;
}

// Writes 16-bit stereo FLAC (Windows' encoder) and returns its size.
static long Flac(float[] stereo, string path)
{
    var wav = Path.ChangeExtension(path, ".wav");
    using (var writer = new WaveFileWriter(wav, new WaveFormat(Rate, 16, 2)))
        foreach (var s in stereo)
            writer.WriteSample(s);
    using (var reader = new WaveFileReader(wav))
        MediaFoundationEncoder.EncodeToFlac(reader, path);
    File.Delete(wav);
    return new FileInfo(path).Length;
}
