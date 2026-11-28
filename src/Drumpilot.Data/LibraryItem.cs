namespace Drumpilot.Data;

/// <summary>Practice type of a library item (vision.md): technique exercises have a BPM goal, songs an original tempo.</summary>
public enum LibraryItemType
{
    Technique,
    Song,
}

/// <summary>
/// A song or exercise in the library (table <c>LibraryItems</c>, docs/architecture.md#data-sqlite). The Core model is stored as
/// versioned JSON (<see cref="Core.Music.SongSerializer"/>); title, artist and tags are copied into columns for listing and search.
/// </summary>
public sealed class LibraryItem
{
    public int Id { get; set; }

    /// <summary>Single user for now; kept so multiple profiles can be added later (ADR-0003).</summary>
    public int ProfileId { get; set; } = 1;

    public LibraryItemType Type { get; set; }
    public required string Title { get; set; }
    public string? Artist { get; set; }

    /// <summary>Tags as a JSON array.</summary>
    public string Tags { get; set; } = "[]";

    /// <summary>The imported file as it was, so it can be parsed again when importers improve (M4).</summary>
    public byte[]? OriginalFile { get; set; }

    /// <summary>Format of <see cref="OriginalFile"/>, e.g. "gp", "musicxml", "midi"; null for songs written in the editor.</summary>
    public string? SourceFormat { get; set; }

    /// <summary>The imported file's name, e.g. "midnight_drive.gp5" (#32).</summary>
    public string? SourceFileName { get; set; }

    /// <summary>SHA-256 of <see cref="OriginalFile"/> (hex): an already imported file is recognised by it (#32).</summary>
    public string? SourceHash { get; set; }

    /// <summary>The parsed Core model (SongSerializer JSON, schema version inside).</summary>
    public required string SongJson { get; set; }

    public double? BpmGoal { get; set; }

    /// <summary>A bundled exercise of the starter courses (#56): it lives on the Courses page only, not in the library's list.</summary>
    public bool IsBundled { get; set; }

    /// <summary>The book a bundled exercise came with (#143, <see cref="Book.Key"/>); it stays when the book is removed, so importing
    /// the book again finds the exercise with its progress.</summary>
    public string? BookKey { get; set; }

    /// <summary>The pass rule of a technique (#52): clean runs in a row, minimum accuracy (0–1), most missed notes; null = the default
    /// (3, 90 %, 0).</summary>
    public int? PassRuns { get; set; }

    public double? PassAccuracy { get; set; }
    public int? PassMaxMissed { get; set; }

    /// <summary>The song an exercise was cut from (#55) and its written bars there (0-based); null for everything else.</summary>
    public int? SourceItemId { get; set; }

    public int? SourceFirstBar { get; set; }
    public int? SourceLastBar { get; set; }

    /// <summary>The exercise's own strictness (#52, mockup 06); null = the default of its practice type (#47).</summary>
    public Drumpilot.Core.Judging.Strictness? Strictness { get; set; }

    /// <summary>The best grade of a Perform run (#40), with its score and when it was played; null = never performed.</summary>
    public Drumpilot.Core.Judging.PerformGrade? BestGrade { get; set; }

    /// <summary>The highest tempo at which the pass rule held (#53, "best clean tempo"), and when; null = not yet.</summary>
    public double? BestCleanBpm { get; set; }

    public DateTimeOffset? BestCleanAt { get; set; }

    public double? BestGradeScore { get; set; }
    public DateTimeOffset? BestGradeAt { get; set; }
    public double? OriginalTempo { get; set; }
    /// <summary>The backing track (#63): its copy in the data folder (relative, e.g. "media/backing/ab12….mp3") and its file name.</summary>
    public string? BackingFile { get; set; }

    public string? BackingName { get; set; }

    /// <summary>Where the song starts in the backing track, in ms (#64; negative: the song starts before the audio).</summary>
    public double BackingOffsetMs { get; set; }

    /// <summary>Bars pinned to the backing track (#64) as JSON: [{"bar":0,"audioMs":1520}, …]; null = none (the offset alone).</summary>
    public string? BackingAnchors { get; set; }

    /// <summary>The song's relative speed against its recording (#139); null = 100 %.</summary>
    public double? BackingSpeed { get; set; }

    /// <summary>The drumless intro played before the song with its backing track (#142), as song JSON (empty bars); null = left out.</summary>
    public string? BackingIntro { get; set; }

    /// <summary>The mixer of the song (#66) as JSON (<see cref="SongMix"/>); null = the default volumes of the settings.</summary>
    public string? Mix { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
