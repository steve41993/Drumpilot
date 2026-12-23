using System.Text.Json;
using System.Text.Json.Serialization;

namespace Drumpilot.App.Services;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>Where the main window was, so it reopens on the same monitor with the same size.</summary>
public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool Maximized);

/// <summary>Small per-user settings, including the audio output. Library, history and MIDI device profiles live in the database (#16).</summary>
public sealed record AppSettings
{
    public AppTheme Theme { get; init; } = AppTheme.System;

    /// <summary>Colour-blind safe feedback colours (#87).</summary>
    public bool ColourBlindFeedback { get; init; }

    /// <summary>#209: the notated drums were switched off once for the play view (the new default), in setups from before it.</summary>
    public bool NotatedDrumsOffOnce { get; init; }

    /// <summary>#209: the settings with the notated drums switched off once (a setup from before the new default); after that, the
    /// player's choice stays.</summary>
    public AppSettings WithNotatedDrumsOffOnce() => NotatedDrumsOffOnce ? this
        : this with { DrumPlayback = DrumPlayback with { Enabled = false }, NotatedDrumsOffOnce = true };

    /// <summary>An AI assistant may use Drumpilot through its MCP server (#195): off until the player switches it on.</summary>
    public bool AssistantEnabled { get; init; }

    /// <summary>How long the last start took until the window opened (#170): more than half a second shows the splash.</summary>
    public int? LastStartMs { get; init; }

    /// <summary>The free-play metronome (#148).</summary>
    public FreeMetronomeSettings FreeMetronome { get; init; } = new();
    public WindowPlacement? MainWindow { get; init; }

    /// <summary>The play view's own window (second monitor, #22).</summary>
    public WindowPlacement? PlayWindow { get; init; }

    /// <summary>Where sticking letters are drawn in the notation (#92).</summary>
    public Drumpilot.Notation.StickingPlacement Sticking { get; init; }

    /// <summary>The play view in scroll mode (#45) and how wide its bars are.</summary>
    public bool PlayScroll { get; init; }

    public ScrollSpeed ScrollSpeed { get; init; } = ScrollSpeed.Normal;

    /// <summary>The ASIO output (#18).</summary>
    public Drumpilot.Audio.AudioOutputSettings Audio { get; init; } = new();

    /// <summary>Metronome and count-in (#20).</summary>
    public Drumpilot.Audio.MetronomeSettings Metronome { get; init; } = new();

    /// <summary>SoundFont playback of the drum part (#21).</summary>
    public Drumpilot.Audio.DrumPlaybackSettings DrumPlayback { get; init; } = new();

    /// <summary>The drum module's MIDI input (#24).</summary>
    public Drumpilot.Midi.MidiInputSettings Midi { get; init; } = new();

    /// <summary>Optional voices of the player's kit (#119), e.g. "crash2 china": rows in the editor and the mapping. A string, so the
    /// settings stay comparable as values.</summary>
    public string KitVoices { get; init; } = "";

    /// <summary>Settings → Library: folders whose new files appear in the library to review (#121), one path per line (a string, so the
    /// settings stay comparable as values).</summary>
    public string WatchFolders { get; init; } = "";

    /// <summary>Settings → Practice: the difficulty of judging (#31).</summary>
    public PracticeSettings Practice { get; init; } = new();

    /// <summary>The tempo trainer's steps of the play view (#42); start and target tempo belong to the song.</summary>
    public TempoTrainerOptions TempoTrainer { get; init; } = new();

    /// <summary>Practice: counters, score and run summary on; off = feedback only, the coloured notes and wrong hits (#46). Perform always scores.</summary>
    public bool Scoring { get; init; } = true;

    /// <summary>The starter library version last put into the library (#56); a newer one adds its new courses.</summary>
    public int StarterLibraryVersion { get; init; }

    /// <summary>The gap click's patterns of the play view (#44); whether it is on belongs to the session.</summary>
    public GapClickOptions GapClick { get; init; } = new();

    /// <summary>Backup and restore (#88): the last backup and the reminder.</summary>
    public BackupOptions Backup { get; init; } = new();

    /// <summary>Settings → Audio: the model that removes the drums from backing tracks (#157).</summary>
    public DrumRemovalSettings DrumRemoval { get; init; } = new();

    /// <summary>
    /// Settings → Audio: how far a bar may be from the recording before Auto-align gives it a pin of its own (#180), in ms; smaller
    /// follows the recording more closely with more pins.
    /// </summary>
    public double AutoAlignToleranceMs { get; init; } = Drumpilot.Audio.AlignmentAnalysis.DefaultToleranceMs;
}

/// <summary>
/// Drum removal for backing tracks (#157, ADR-0008): an HTDemucs ONNX file the user downloaded themselves (null = the bundled
/// Spleeter, basic quality) and whether it runs at High quality (50 % overlap, 2 shifts, ≈ 3× slower).
/// </summary>
public sealed record DrumRemovalSettings
{
    public string? ModelPath { get; init; }
    public bool HighQuality { get; init; }
}

/// <summary>Backups (#88): when the last one was made and after how many days the library reminds of the next (0 = never).</summary>
public sealed record BackupOptions
{
    public DateTimeOffset? LastBackupAt { get; init; }
    public int ReminderDays { get; init; } = 30;
}

/// <summary>Gap click (#44): the last mode chosen and its settings.</summary>
public sealed record GapClickOptions
{
    public Drumpilot.Core.Practice.GapClickMode Mode { get; init; } = Drumpilot.Core.Practice.GapClickMode.Pattern;
    public int BarsOn { get; init; } = 2;
    public int BarsOff { get; init; } = 2;
    public int RandomPercent { get; init; } = 30;
    public Drumpilot.Core.Practice.GapBeats Beats { get; init; }
}

/// <summary>Tempo trainer (#42): +StepBpm after CleanLoops clean rounds (with at least CleanPerfectPercent % Perfect, #131), −SlowDownBpm after
/// FailedLoops failed ones at one tempo (0 = off), burst rounds +BurstPercent. The defaults are the exercises' rule (owner, #56): +5 after 5
/// clean, −5 after 10 failed.</summary>
public sealed record TempoTrainerOptions
{
    public int StepBpm { get; init; } = 5;
    public int CleanLoops { get; init; } = 5;
    public int SlowDownBpm { get; init; } = 5;
    public int FailedLoops { get; init; } = 10;
    public int BurstPercent { get; init; } = 10;
    public int CleanPerfectPercent { get; init; } = 80;

    /// <summary>The options as saved before #56 still at the old defaults (+2 after 2, no slow-down): they become the new defaults.</summary>
    public TempoTrainerOptions Upgraded() => (StepBpm, CleanLoops, SlowDownBpm) == (2, 2, 0) ? this with { StepBpm = 5, CleanLoops = 5, SlowDownBpm = 5 } : this;
}

/// <summary>The difficulty preset and the windows of Custom (ms), one choice for everything for now (#31).</summary>
public sealed record PracticeSettings
{
    public Drumpilot.Core.Judging.Difficulty Difficulty { get; init; } = Drumpilot.Core.Judging.Difficulty.Normal;
    public double CustomPerfectMs { get; init; } = 30;
    public double CustomHitMs { get; init; } = 60;
    public double CustomMissedBeyondMs { get; init; } = 120;

    /// <summary>Strictness by practice type (#47, docs/judging.md#strictness): songs count the instrument group, techniques the exact pad.</summary>
    public Drumpilot.Core.Judging.Strictness SongStrictness { get; init; } = Drumpilot.Core.Judging.Strictness.Lenient;

    public Drumpilot.Core.Judging.Strictness TechniqueStrictness { get; init; } = Drumpilot.Core.Judging.Strictness.Strict;

    /// <summary>The windows judging uses.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Drumpilot.Core.Judging.JudgingSettings Judging =>
        Drumpilot.Core.Judging.JudgingSettings.Of(Difficulty) ?? new(CustomPerfectMs, CustomHitMs, CustomMissedBeyondMs);
}

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON. Missing or corrupt files fall back to defaults.</summary>
public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    // #222: a property, not a static initializer: loading this class (any test creating a store) must not resolve the data folder.
    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "settings.json");

    public string FilePath { get; } = path;

    /// <summary>How often the settings were read, process-wide (#206: each read parses the whole file).</summary>
    public static long Loads => Interlocked.Read(ref _loads);

    private static long _loads;

    // #206: the settings as last read or written, per file, with the file's write time and size then. The file holds the VST plug-ins'
    // states (hundreds of KB), and reading it is frequent: parsing it every time allocated large strings, whose collections pause the
    // audio. A file changed from outside (another write time or size) is read again.
    private static readonly Dictionary<string, (AppSettings Settings, DateTime Written, long Length)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The settings; read from the file only when it changed since the last read or save.</summary>
    public AppSettings Load()
    {
        var file = new FileInfo(FilePath);
        lock (SaveGate)
        {
            if (!file.Exists)
                return new();
            if (Cache.TryGetValue(FilePath, out var cached) && cached.Written == file.LastWriteTimeUtc && cached.Length == file.Length)
                return cached.Settings;
            Interlocked.Increment(ref _loads);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new();
                    Cache[FilePath] = (settings, file.LastWriteTimeUtc, file.Length);
                    return settings;
                }
                catch (JsonException)
                {
                    // #235: a damaged file is kept next to the settings, because the next save replaces it.
                    TryKeepDamaged();
                    var last = cached.Settings ?? new();
                    Cache[FilePath] = (last, file.LastWriteTimeUtc, file.Length);
                    return last;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // #235: held for a moment by another program (a virus scanner, a backup). Taking that for "no settings" lost them all
                    // with the next save.
                    if (attempt == 10)
                        return cached.Settings ?? new();
                    Thread.Sleep(10 * attempt);
                }
            }
        }
    }

    /// <summary>What a settings file that cannot be parsed is kept as (#235).</summary>
    public const string DamagedSuffix = ".damaged";

    private void TryKeepDamaged()
    {
        try
        {
            File.Copy(FilePath, FilePath + DamagedSuffix, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static readonly object SaveGate = new();

    /// <summary>
    /// Writes the settings to a temporary file and moves it over the old one, so a crash never leaves half a file. One save at a
    /// time (#182: two at once shared the temporary file), and the move is tried again for a moment when the file is held (a virus
    /// scanner, an overlapping read).
    /// </summary>
    public void Save(AppSettings settings)
    {
        lock (SaveGate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = $"{FilePath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temp, FilePath, overwrite: true);
                    var written = new FileInfo(FilePath);
                    Cache[FilePath] = (settings, written.LastWriteTimeUtc, written.Length); // #206: the next load needs no read
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10)
                {
                    Thread.Sleep(10 * attempt);
                }
                catch
                {
                    File.Delete(temp);
                    throw;
                }
            }
        }
    }
}

/// <summary>The free-play metronome (#148): clicks of the beat note per minute, the metre, the subdivision and the accent on 1.</summary>
public sealed record FreeMetronomeSettings(int Bpm = 100, int Numerator = 4, int Denominator = 4,
    Drumpilot.Audio.Subdivision Subdivision = Drumpilot.Audio.Subdivision.None, bool Accent = true);
