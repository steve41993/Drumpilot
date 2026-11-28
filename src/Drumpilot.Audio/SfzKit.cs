using System.Globalization;
using System.Text.RegularExpressions;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Drumpilot.Audio;

/// <summary>
/// A sample kit in SFZ format (#86), the subset drum kits use: &lt;control&gt; / &lt;global&gt; / &lt;master&gt; / &lt;group&gt; /
/// &lt;region&gt; with inherited opcodes, <c>#define</c>, note names (c4 = 60), <c>sample</c>, <c>default_path</c>, <c>key</c> /
/// <c>lokey</c> / <c>hikey</c>, <c>lovel</c> / <c>hivel</c> (velocity layers), <c>seq_position</c> or <c>lorand</c> (round robin),
/// the volumes of all headers (dB), <c>amplitude</c>, <c>pan</c>, <c>tune</c> / <c>transpose</c> and <c>offset</c>, and the ARIA
/// extensions big kits use: <c>#include</c>, the <c>sw_default</c> keyswitch, and controller defaults (<c>set_cc</c> / <c>set_hdcc</c>)
/// for <c>locc</c> / <c>hicc</c> conditions and <c>amplitude_onccN</c> / <c>pan_onccN</c>. Regions that play together (several
/// microphones of one strike) are mixed into one sound; release triggers are left out. Samples (WAV, FLAC, OGG …) are decoded, made stereo and resampled to the engine's rate; per strength
/// at most <see cref="MaxVariants"/> round-robin variants and a few seconds are kept, so a large kit fits in memory.
/// </summary>
public static partial class SfzKit
{
    public const int MaxVariants = 4;
    public const int MaxLayers = 8;

    private const double DrumSeconds = 2.5;
    private const double CymbalSeconds = 5;
    private static readonly HashSet<int> Cymbals = [46, 49, 51, 52, 53, 55, 57, 59];
    private static readonly string[] Volumes = ["volume", "group_volume", "master_volume", "global_volume"];

    // Gain is linear (volumes, amplitude and the controllers on them); Pan −1 … 1; Cents the tuning.
    private sealed record Region(string Sample, int LoKey, int HiKey, int LoVel, int HiVel, string Round, float Gain, float Pan, double Cents,
        long Offset);

    /// <summary>Loads the kit's sounds for <paramref name="keys"/> (the General MIDI keys Drumpilot plays). Takes a while for a big
    /// kit; run it off the UI thread.</summary>
    /// <exception cref="InvalidDataException">The file has no drum sounds Drumpilot can play, or cannot be read.</exception>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static KitSounds Load(string path, int sampleRate, IEnumerable<int> keys, CancellationToken cancel = default)
    {
        var wanted = keys.ToHashSet();
        List<Region> regions;
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            regions = Parse(Expand(File.ReadAllText(path), folder, 0), folder);
        }
        catch (IOException e)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} could not be read: {e.Message}", e);
        }

        var decoded = new Dictionary<string, float[]?>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<int, KitLayer[]>();
        foreach (var key in wanted.Order())
        {
            cancel.ThrowIfCancellationRequested();
            var strengths = regions.Where(r => r.LoKey <= key && key <= r.HiKey)
                .GroupBy(r => r.HiVel).OrderBy(g => g.Key).TakeLast(MaxLayers).ToList();
            var layers = new List<KitLayer>();
            foreach (var strength in strengths)
                foreach (var variant in strength.GroupBy(r => r.Round).Take(MaxVariants))
                {
                    // The regions of one variant sound together: their samples are mixed.
                    var seconds = Cymbals.Contains(key) ? CymbalSeconds : DrumSeconds;
                    var parts = variant.Where(r => r.Gain > 0).Select(r => (Sound: Sample(r, decoded, sampleRate, seconds), r.Gain, r.Pan))
                        .Where(p => p.Sound is not null).ToList();
                    if (parts.Count == 0)
                        continue;
                    // #206: mixed in a pooled buffer; Trim copies what is kept (a full-length array per variant was garbage).
                    var length = parts.Max(p => p.Sound!.Length);
                    var mix = System.Buffers.ArrayPool<float>.Shared.Rent(length);
                    try
                    {
                        Array.Clear(mix, 0, length);
                        foreach (var (sound, gain, pan) in parts)
                        {
                            // Pan as a balance: the far side turned down.
                            var left = gain * Math.Min(1, 1 - pan);
                            var right = gain * Math.Min(1, 1 + pan);
                            for (var i = 0; i + 1 < sound!.Length; i += 2)
                            {
                                mix[i] += sound[i] * left;
                                mix[i + 1] += sound[i + 1] * right;
                            }
                        }
                        layers.Add(new KitLayer(strength.Key, KitSounds.Trim(mix.AsSpan(0, length))));
                    }
                    finally
                    {
                        System.Buffers.ArrayPool<float>.Shared.Return(mix);
                    }
                }
            if (layers.Count > 0)
                result[key] = [.. layers];
        }
        if (result.Count == 0)
            throw new InvalidDataException($"{Path.GetFileName(path)} has no drum sounds on the General MIDI notes Drumpilot plays.");
        return new KitSounds(sampleRate, result, VelocityCurve.Squared);
    }

    // A sample once per file: decoded, from its offset, stereo, at the engine's rate, at most a few seconds.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static float[]? Sample(Region region, Dictionary<string, float[]?> cache, int sampleRate, double seconds)
    {
        var id = $"{region.Sample}|{region.Offset}|{region.Cents}|{seconds}";
        if (cache.TryGetValue(id, out var cached))
            return cached;
        float[]? sound = null;
        try
        {
            using WaveStream reader = region.Sample.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
                ? new WaveFileReader(region.Sample)
                : new MediaFoundationReader(region.Sample);
            ISampleProvider provider = reader.ToSampleProvider();
            var channels = provider.WaveFormat.Channels;
            var skip = region.Offset * channels;
            // Tuned: played faster or slower, as if recorded at another rate.
            var fileRate = (int)Math.Round(provider.WaveFormat.SampleRate * Math.Pow(2, region.Cents / 1200));
            if (fileRate != sampleRate || provider.WaveFormat.SampleRate != sampleRate)
            {
                skip = 0; // offsets count in the file's own frames: skip them before resampling
                var buffer0 = new float[Math.Max(channels, (int)Math.Min(region.Offset * channels, 1 << 20))];
                for (var left = region.Offset * channels; left > 0;)
                {
                    var read0 = provider.Read(buffer0.AsSpan(0, (int)Math.Min(buffer0.Length, left)));
                    if (read0 <= 0)
                        break;
                    left -= read0;
                }
                if (fileRate != provider.WaveFormat.SampleRate)
                    provider = new Retuned(provider, fileRate);
                provider = new WdlResamplingSampleProvider(provider, sampleRate);
            }
            // #206: straight into a pooled buffer of the longest it may be, then one copy of what was read (a list grown sample by
            // sample, then copied, made the built-in kit's load allocate several times its size: garbage while the app starts).
            var max = (int)(seconds * sampleRate) * 2;
            var samples = System.Buffers.ArrayPool<float>.Shared.Rent(max);
            var buffer = System.Buffers.ArrayPool<float>.Shared.Rent(4096 * channels);
            try
            {
                var count = 0;
                int read;
                while (count < max && (read = provider.Read(buffer.AsSpan(0, 4096 * channels))) > 0)
                    for (var i = 0; i + channels <= read && count < max; i += channels)
                    {
                        if (skip > 0)
                        {
                            skip -= channels;
                            continue;
                        }
                        samples[count++] = buffer[i];
                        samples[count++] = channels > 1 ? buffer[i + 1] : buffer[i];
                    }
                sound = samples.AsSpan(0, count).ToArray();
            }
            finally
            {
                System.Buffers.ArrayPool<float>.Shared.Return(samples);
                System.Buffers.ArrayPool<float>.Shared.Return(buffer);
            }
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidDataException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // A missing or broken sample leaves its region out.
        }
        cache[id] = sound;
        return sound;
    }

    // A sample provider played at another rate: its samples unchanged, so resampled to the engine's rate it sounds higher or lower.
    private sealed class Retuned(ISampleProvider source, int rate) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, source.WaveFormat.Channels);

        public int Read(Span<float> buffer) => source.Read(buffer);
    }

    /// <summary>The text with every <c>#include "file"</c> replaced by the file (paths from the main file's folder, as ARIA and sfizz
    /// read them); a missing file is left out, includes nest at most 16 deep.</summary>
    internal static string Expand(string text, string folder, int depth) => IncludePattern().Replace(text, m =>
    {
        var file = Path.GetFullPath(Path.Combine(folder, m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar)));
        return depth < 16 && File.Exists(file) ? Expand(File.ReadAllText(file), folder, depth + 1) : "";
    });

    private static List<Region> Parse(string text, string folder)
    {
        // #define $NAME value (several may share a line), then substitution: at each $ the longest defined name; comments out.
        var defines = new Dictionary<string, string>();
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw;
            var comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0)
                line = line[..comment];
            if (line.Contains("#define", StringComparison.Ordinal))
            {
                foreach (var part in line.Split("#define", StringSplitOptions.RemoveEmptyEntries))
                    if (DefinePattern().Match(part) is { Success: true } define)
                        defines[define.Groups[1].Value] = Substitute(define.Groups[2].Value.Trim(), defines);
                continue;
            }
            lines.Add(Substitute(line, defines));
        }
        var all = string.Join("\n", lines);

        var levels = new Dictionary<string, Dictionary<string, string>>
        {
            ["control"] = [], ["global"] = [], ["master"] = [], ["group"] = [],
        };
        var found = new List<Dictionary<string, string>>();
        var controllers = new Dictionary<int, double>(); // set_ccN / set_hdccN: a controller's value before anything is played
        Dictionary<string, string>? region = null;
        Dictionary<string, string>? ignored = null; // <curve>, <effect>, <midi> …
        var current = "group";
        void Close()
        {
            if (region is null)
                return;
            var op = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var level in new[] { "global", "master", "group" })
                foreach (var (k, v) in levels[level])
                    op[k] = v;
            foreach (var (k, v) in region)
                op[k] = v;
            op["default_path"] = levels["control"].GetValueOrDefault("default_path") ?? "";
            found.Add(op);
        }

        foreach (Match token in TokenPattern().Matches(all))
        {
            if (token.Groups["header"].Success)
            {
                Close();
                region = null;
                ignored = null;
                var header = token.Groups["header"].Value.ToLowerInvariant();
                current = header;
                if (header == "region")
                    region = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                else if (levels.ContainsKey(header))
                {
                    levels[header] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    // A new header resets the ones below it.
                    foreach (var below in header switch { "global" => new[] { "master", "group" }, "master" => ["group"], _ => [] })
                        levels[below] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                else
                    ignored = [];
                continue;
            }
            var name = token.Groups["name"].Value;
            var value = token.Groups["value"].Value.Trim();
            if (SetControllerPattern().Match(name) is { Success: true } set && Number(value) is { } setTo)
                controllers[int.Parse(set.Groups[2].Value, CultureInfo.InvariantCulture)] = set.Groups[1].Value.Length > 0 ? setTo * 127 : setTo;
            (region ?? ignored ?? levels.GetValueOrDefault(current) ?? levels["group"])[name] = value;
        }
        Close();

        // The keyswitch in force before anything is pressed: sw_default.
        var keyswitch = found.Select(o => o.GetValueOrDefault("sw_default")).FirstOrDefault(v => v is not null) is { } sw ? Note(sw) : null;
        var regions = new List<Region>();
        foreach (var op in found)
            if (Strike(op, controllers, keyswitch, folder) is { } strike)
                regions.Add(strike);
        return regions;
    }

    // A region that sounds when a pad is struck, as the kit is when loaded (controllers at their set values, the default keyswitch);
    // null for release triggers, controller triggers, held-keyswitch and silent regions.
    private static Region? Strike(Dictionary<string, string> op, Dictionary<int, double> controllers, int? keyswitch, string folder)
    {
        if (op.GetValueOrDefault("trigger") is { } trigger && trigger.ToLowerInvariant() is not ("attack" or "first" or "legato"))
            return null; // release triggers are not strikes
        if (op.GetValueOrDefault("sample") is not { Length: > 0 } sample || sample.StartsWith('*') || op.GetValueOrDefault("end") == "-1")
            return null;
        if (op.Keys.Any(k => k.StartsWith("on_locc", StringComparison.OrdinalIgnoreCase) || k.StartsWith("on_hicc", StringComparison.OrdinalIgnoreCase))
            || op.ContainsKey("sw_down") || op.ContainsKey("sw_previous"))
            return null; // played by a controller, or only while a key is held
        if (op.GetValueOrDefault("sw_last") is { } last && keyswitch is not null && Note(last) != keyswitch)
            return null; // another keyswitch's articulation
        double Controller(int cc) => controllers.GetValueOrDefault(cc);
        foreach (var (k, v) in op)
            if (ControllerRangePattern().Match(k) is { Success: true } range && Number(v) is { } bound)
            {
                var cc = Controller(int.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture));
                if (range.Groups[1].Value.Equals("lo", StringComparison.OrdinalIgnoreCase) ? cc < bound : cc > bound)
                    return null; // e.g. a microphone switched off, or another hi-hat pedal position
            }

        var file = Path.GetFullPath(Path.Combine(folder, (op["default_path"] + sample).Replace('\\', Path.DirectorySeparatorChar)));
        int lo, hi;
        if (op.GetValueOrDefault("key") is { } key && Note(key) is { } k1)
            (lo, hi) = (k1, k1);
        else
            (lo, hi) = (Note(op.GetValueOrDefault("lokey") ?? "0") ?? 0, Note(op.GetValueOrDefault("hikey") ?? "127") ?? 127);
        var round = op.GetValueOrDefault("seq_position") ?? op.GetValueOrDefault("lorand") ?? "";

        // Level: the volumes of every header (dB) and the amplitude (%), scaled by the controllers that set it (a microphone's fader).
        var db = Volumes.Sum(o => Number(op.GetValueOrDefault(o)) ?? 0);
        var gain = MathF.Pow(10, (float)db / 20) * (float)((Number(op.GetValueOrDefault("amplitude")) ?? 100) / 100);
        var pan = (Number(op.GetValueOrDefault("pan")) ?? 0) / 100;
        foreach (var (k, v) in op)
            if (ModulationPattern().Match(k) is { Success: true } mod && Number(v) is { } depth)
            {
                var cc = int.Parse(mod.Groups[2].Value, CultureInfo.InvariantCulture);
                var at = Controller(cc) / 127;
                if (mod.Groups[1].Value.Equals("amplitude", StringComparison.OrdinalIgnoreCase))
                    gain *= (float)(depth / 100 * at);
                else // pan: curve 1 is bipolar (the middle is centre)
                    pan += depth / 100 * (Number(op.GetValueOrDefault($"pan_curvecc{cc}")) == 1 ? 2 * at - 1 : at);
            }
        var cents = (Number(op.GetValueOrDefault("tune")) ?? 0) + 100 * (Number(op.GetValueOrDefault("transpose")) ?? 0);
        return new Region(file, lo, hi, Int(op, "lovel", 1), Int(op, "hivel", 127), round, gain, (float)Math.Clamp(pan, -1, 1),
            cents, long.TryParse(op.GetValueOrDefault("offset"), out var offset) ? offset : 0);
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    // Each $NAME replaced by its value: the longest defined name at that place ($MIC_$ART is $MIC, then _, then $ART).
    private static string Substitute(string line, Dictionary<string, string> defines)
    {
        if (defines.Count == 0 || !line.Contains('$'))
            return line;
        var result = new System.Text.StringBuilder(line.Length);
        for (var i = 0; i < line.Length;)
        {
            if (line[i] != '$')
            {
                result.Append(line[i++]);
                continue;
            }
            var end = i + 1;
            while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] == '_'))
                end++;
            var matched = false;
            for (var length = end - i; length > 1; length--)
                if (defines.TryGetValue(line.Substring(i, length), out var value))
                {
                    result.Append(value);
                    i += length;
                    matched = true;
                    break;
                }
            if (!matched)
                result.Append(line[i++]);
        }
        return result.ToString();
    }

    private static int Int(Dictionary<string, string> op, string name, int fallback) =>
        int.TryParse(op.GetValueOrDefault(name), out var value) ? value : fallback;

    /// <summary>A key as a number or a note name (c4 = 60, c#4 / db4 = 61); null if neither.</summary>
    internal static int? Note(string text)
    {
        text = text.Trim();
        if (int.TryParse(text, out var number))
            return number is >= 0 and <= 127 ? number : null;
        var match = NotePattern().Match(text.ToLowerInvariant());
        if (!match.Success)
            return null;
        var step = "c d ef g a b".IndexOf(match.Groups[1].Value[0], StringComparison.Ordinal);
        var semitone = match.Groups[2].Value switch { "#" => 1, "b" => -1, _ => 0 };
        var value = (int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) + 1) * 12 + step + semitone;
        return value is >= 0 and <= 127 ? value : null;
    }

    [GeneratedRegex(@"^\s*(\$\w+)\s+(.*)$")]
    private static partial Regex DefinePattern();

    [GeneratedRegex(@"^\s*#include\s+""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex IncludePattern();

    // <header>, or name=value where a value runs until the next opcode or header (sample paths may contain spaces).
    [GeneratedRegex(@"<(?<header>\w+)>|(?<name>[A-Za-z_][\w]*)=(?<value>.*?)(?=\s+[A-Za-z_][\w]*=|\s*<|\s*$)", RegexOptions.Multiline)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^set_(hd)?cc(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex SetControllerPattern();

    [GeneratedRegex(@"^(lo|hi)cc(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ControllerRangePattern();

    [GeneratedRegex(@"^(amplitude|pan)_oncc(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ModulationPattern();

    [GeneratedRegex(@"^([a-g])(#|b)?(-?\d+)$")]
    private static partial Regex NotePattern();
}
