using NAudio.Wave;

namespace Drumpilot.Audio.Stems;

/// <summary>
/// The drumless version of a backing track (#68, ADR-0008): stored next to the recording as
/// <c>&lt;name&gt;.nodrums.&lt;model&gt;.wav</c>. It is a property of the recording, not of a song: two songs with the same recording
/// share it. It is 16-bit WAV at 44.1 kHz, lossless, so it stays sample-aligned with the recording (an encoder's delay would shift it).
/// </summary>
public static class Drumless
{
    /// <summary>The drumless file of <paramref name="backing"/> (a path or a stored relative path) for <paramref name="model"/>.</summary>
    public static string FileFor(string backing, string model)
    {
        var name = Math.Max(backing.LastIndexOf('/'), backing.LastIndexOf('\\')) + 1;
        var dot = backing.LastIndexOf('.');
        var stem = dot > name ? backing[..dot] : backing;
        return $"{stem}.nodrums.{model}.wav";
    }

    /// <summary>The best drumless version there is of the recording at <paramref name="backingPath"/>, or null.</summary>
    public static (string Path, string Model)? Best(string backingPath) =>
        DrumModels.ByQuality.Select(m => (Path: FileFor(backingPath, m), Model: m)).Where(f => File.Exists(f.Path)).Cast<(string, string)?>().FirstOrDefault();

    /// <summary>Every drumless version of the recording (deleted with it, or replaced by a better one).</summary>
    public static IEnumerable<string> All(string backingPath) => DrumModels.ByQuality.Select(m => FileFor(backingPath, m)).Where(File.Exists);

    /// <summary>
    /// Separates the recording at <paramref name="backingPath"/> with <paramref name="separator"/> and stores its drumless version;
    /// the versions of weaker models are deleted. Returns the stored file.
    /// </summary>
    /// <exception cref="InvalidDataException">The recording cannot be decoded.</exception>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string Create(string backingPath, IDrumSeparator separator, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var decoded = BackingTrack.Decode(backingPath, IDrumSeparator.SampleRate);
        cancel.ThrowIfCancellationRequested();
        var drumless = separator.RemoveDrums(decoded.Samples.ToArray(), progress, cancel);
        var path = FileFor(backingPath, separator.Key);
        Write(path, drumless, IDrumSeparator.SampleRate);
        var rank = DrumModels.ByQuality.ToList().IndexOf(separator.Key);
        foreach (var weaker in DrumModels.ByQuality.Skip(rank + 1).Select(m => FileFor(backingPath, m)).Where(File.Exists))
            TryDelete(weaker);
        return path;
    }

    /// <summary>Writes interleaved stereo as 16-bit WAV, through a temporary file so a half-written file is never taken for a result.</summary>
    public static void Write(string path, float[] stereo, int sampleRate)
    {
        var temporary = path + ".part";
        using (var writer = new WaveFileWriter(temporary, new WaveFormat(sampleRate, 16, 2)))
        {
            var buffer = new byte[2 * 8192];
            for (var i = 0; i < stereo.Length; i += 8192)
            {
                var count = Math.Min(8192, stereo.Length - i);
                for (var j = 0; j < count; j++)
                {
                    var v = (short)Math.Round(Math.Clamp(stereo[i + j], -1f, 1f) * short.MaxValue);
                    buffer[2 * j] = (byte)v;
                    buffer[2 * j + 1] = (byte)(v >> 8);
                }
                writer.Write(buffer, 0, 2 * count);
            }
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Deletes every drumless version of the recording at <paramref name="backingPath"/> (the recording is gone).</summary>
    public static void DeleteAll(string backingPath)
    {
        foreach (var file in All(backingPath))
            TryDelete(file);
        DeleteOwnSource(backingPath);
    }

    /// <summary>A drumless file the user brought (#169): the copy next to the recording, its original name and where it lies in the recording.</summary>
    public sealed record OwnFile(string SourcePath, string Name, double? OffsetMs);

    private sealed record OwnInfo(string Name, double? OffsetMs);

    private static string OwnInfoFor(string backing) => FileFor(backing, DrumModels.Own)[..^".wav".Length] + ".json";

    private static string OwnSourcePrefix(string backing) => FileFor(backing, DrumModels.Own)[..^".wav".Length] + ".source";

    /// <summary>The user's own drumless file for the recording at <paramref name="backingPath"/>, or null.</summary>
    public static OwnFile? Own(string backingPath)
    {
        var prefix = OwnSourcePrefix(backingPath);
        var directory = Path.GetDirectoryName(prefix)!;
        var source = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, Path.GetFileName(prefix) + ".*").FirstOrDefault()
            : null;
        if (source is null)
            return null;
        OwnInfo? info = null;
        try
        {
            info = System.Text.Json.JsonSerializer.Deserialize<OwnInfo>(File.ReadAllText(OwnInfoFor(backingPath)));
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
        }
        return new OwnFile(source, info?.Name ?? Path.GetFileName(source), info?.OffsetMs);
    }

    /// <summary>
    /// Keeps a copy of the user's drumless file <paramref name="file"/> next to the recording (#169), replacing an earlier one; it
    /// plays once it is aligned and saved (<see cref="SaveOwn"/>). Returns the copy.
    /// </summary>
    public static string AttachOwn(string backingPath, string file)
    {
        DeleteOwnSource(backingPath);
        TryDelete(FileFor(backingPath, DrumModels.Own)); // the old one's aligned result
        var copy = OwnSourcePrefix(backingPath) + Path.GetExtension(file).ToLowerInvariant();
        File.Copy(file, copy, overwrite: true);
        File.WriteAllText(OwnInfoFor(backingPath), System.Text.Json.JsonSerializer.Serialize(new OwnInfo(Path.GetFileName(file), null)));
        return copy;
    }

    /// <summary>
    /// Stores the user's drumless file aligned with the recording (#169): moved by <paramref name="offsetMs"/> and cut to the
    /// recording's length, at 44.1 kHz like the models' results, so it blends with the recording and ranks first.
    /// </summary>
    /// <exception cref="InvalidDataException">A file cannot be decoded.</exception>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string SaveOwn(string backingPath, double offsetMs)
    {
        var own = Own(backingPath) ?? throw new InvalidOperationException("No own drumless file attached.");
        var recording = BackingTrack.Decode(backingPath, IDrumSeparator.SampleRate);
        var source = BackingTrack.Decode(own.SourcePath, IDrumSeparator.SampleRate);
        var path = FileFor(backingPath, DrumModels.Own);
        Write(path, DrumlessAlignment.Shift(source.Samples.ToArray(), recording.Frames, offsetMs, IDrumSeparator.SampleRate), IDrumSeparator.SampleRate);
        File.WriteAllText(OwnInfoFor(backingPath), System.Text.Json.JsonSerializer.Serialize(new OwnInfo(own.Name, offsetMs)));
        return path;
    }

    /// <summary>Drops the user's own drumless file (its copy, offset and aligned result); the models' results stay.</summary>
    public static void DeleteOwn(string backingPath)
    {
        DeleteOwnSource(backingPath);
        TryDelete(FileFor(backingPath, DrumModels.Own));
    }

    private static void DeleteOwnSource(string backingPath)
    {
        if (Own(backingPath) is { } own)
            TryDelete(own.SourcePath);
        TryDelete(OwnInfoFor(backingPath));
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
