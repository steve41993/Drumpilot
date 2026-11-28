using System.Text.Json;
using Drumpilot.Core.Music;
using Microsoft.EntityFrameworkCore;

namespace Drumpilot.Data;

/// <summary>One row of the library list (no song content).</summary>
/// <param name="SourceFormat">Format of the imported file, null for items written in the editor.</param>
public sealed record LibraryEntry(int Id, LibraryItemType Type, string Title, string? Artist, IReadOnlyList<string> Tags,
    double? BpmGoal, double? OriginalTempo, string? SourceFormat, DateTimeOffset UpdatedAt, Drumpilot.Core.Judging.PerformGrade? BestGrade = null)
{
    /// <summary>The pass rule of a technique (#52); the default when the item has none of its own.</summary>
    public Drumpilot.Core.Practice.PassRule PassRule { get; init; } = Drumpilot.Core.Practice.PassRule.Default;

    /// <summary>The item's own strictness (#52); null = its practice type's default.</summary>
    public Drumpilot.Core.Judging.Strictness? Strictness { get; init; }

    /// <summary>The highest tempo at which the pass rule held (#53); null = not yet.</summary>
    public double? BestCleanBpm { get; init; }

    /// <summary>The song an exercise was cut from and its bars (#55); null for everything else.</summary>
    public ExcerptOrigin? Origin { get; init; }

    /// <summary>A bundled starter exercise (#56): shown on the Courses page only.</summary>
    public bool IsBundled { get; init; }

    /// <summary>The book a bundled exercise came with (#143); null for the library's own items.</summary>
    public string? BookKey { get; init; }

    /// <summary>The backing track of the item (#63); null when it has none.</summary>
    public BackingInfo? Backing { get; init; }

    /// <summary>The drumless intro the import left out, played before the song (#142), with or without a backing track (#180); null = left out.</summary>
    public Song? Intro { get; init; }

    /// <summary>The item's own mix (#66); null = the default volumes.</summary>
    public SongMix? Mix { get; init; }

    /// <summary>The stored runs of the item (#57): last practised, last accuracy, practice days; null when never played.</summary>
    public ItemPractice? Practice { get; init; }

    /// <summary>The goal tempo is reached: the pass rule held at it or faster (#53).</summary>
    public bool GoalReached => BestCleanBpm is { } best && GoalTempo is { } goal && best >= goal - 1e-9;

    /// <summary>The tempo practised towards: a technique's BPM goal, a song's original tempo (#52).</summary>
    public double? GoalTempo => Type == LibraryItemType.Technique ? BpmGoal : OriginalTempo;
}

/// <summary>A backing track (#63): its copy in the data folder (relative path), the file name it had, and the offset of #64 in ms.</summary>
public sealed record BackingInfo(string File, string Name, double OffsetMs)
{
    /// <summary>Bars pinned to the recording (#64); empty = the offset alone.</summary>
    public IReadOnlyList<Drumpilot.Core.Music.BackingAnchor> Anchors { get; init; } = [];

    /// <summary>The song's relative speed against the recording outside the pinned bars (#139); 1 = as written.</summary>
    public double Speed { get; init; } = 1;

    /// <summary>The item's drumless intro (<see cref="LibraryEntry.Intro"/>), which the alignment counts in its bars (#142); null = left out.</summary>
    public Song? Intro { get; init; }
}

/// <summary>Where an exercise was cut from (#55): the song's item and its written bars (0-based).</summary>
public sealed record ExcerptOrigin(int ItemId, int FirstBar, int LastBar);

/// <summary>An imported file stored with its library item (#32): name, short format key ("gp5", "mxl"), bytes and SHA-256.</summary>
public sealed record ImportSource(string FileName, string Format, byte[] Data, string Hash);

/// <summary>Library items stored with their song (#16). Each call opens its own short-lived context.</summary>
public sealed class LibraryRepository(string databasePath, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>Stores a new item; title, artist and tags come from the song's metadata. An imported item keeps its original file.</summary>
    /// <param name="bookKey">The book a bundled exercise comes with (#143).</param>
    public int Add(Song song, LibraryItemType type, double? bpmGoal = null, ImportSource? source = null, ExcerptOrigin? origin = null, bool bundled = false,
        string? bookKey = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var now = _clock.GetUtcNow();
        var item = new LibraryItem
        {
            Type = type,
            Title = song.Metadata.Title,
            SongJson = "",
            BpmGoal = bpmGoal,
            IsBundled = bundled,
            BookKey = bookKey,
            OriginalFile = source?.Data,
            SourceFormat = source?.Format,
            SourceFileName = source?.FileName,
            SourceHash = source?.Hash,
            SourceItemId = origin?.ItemId,
            SourceFirstBar = origin?.FirstBar,
            SourceLastBar = origin?.LastBar,
            OriginalTempo = type == LibraryItemType.Song ? song.InitialTempoBpm : null,
            CreatedAt = now,
            UpdatedAt = now,
        };
        Fill(item, song with { Metadata = song.Metadata with { Tags = CleanTags(db, song.Metadata.Tags) } });
        db.LibraryItems.Add(item);
        db.SaveChanges();
        return item.Id;
    }

    /// <summary>
    /// Replaces the content and title of an existing item (saving from the editor). Type and tags belong to the library and are
    /// kept (#17). Returns false if the item does not exist (any more).
    /// </summary>
    public bool Update(int id, Song song) => Change(id, item =>
    {
        var tags = JsonSerializer.Deserialize<string[]>(item.Tags) ?? [];
        Fill(item, song with { Metadata = song.Metadata with { Tags = tags } });
    });

    /// <summary>
    /// "Update item" of a changed import (#121): the reviewed song (with its title, artist and tags) and the new original file replace
    /// the old ones; the id, and with it the BPM goal and later the practice history, stays.
    /// </summary>
    public bool ReplaceImport(int id, Song song, LibraryItemType type, ImportSource source) => Change(id, item =>
    {
        Fill(item, song);
        item.Type = type;
        (item.OriginalFile, item.SourceFormat, item.SourceFileName, item.SourceHash) = (source.Data, source.Format, source.FileName, source.Hash);
        item.OriginalTempo = type == LibraryItemType.Song ? song.InitialTempoBpm : item.OriginalTempo;
    });

    public bool SetType(int id, LibraryItemType type) => Change(id, item => item.Type = type);

    /// <summary>Renames an item (#39): title and artist, also in the stored song. An empty title is not allowed.</summary>
    public bool Rename(int id, string title, string? artist) => !string.IsNullOrWhiteSpace(title) && Change(id, item =>
    {
        var song = SongSerializer.FromJson(item.SongJson);
        Fill(item, song with { Metadata = song.Metadata with { Title = title.Trim(), Artist = string.IsNullOrWhiteSpace(artist) ? null : artist.Trim() } });
    });

    /// <summary>A Perform run was played to the end (#40): keeps the best grade (a better score of the same grade counts too). Returns
    /// whether it is the new best. Practising and editing do not change it, and it does not move the item to the top.</summary>
    public bool RecordPerform(int id, Drumpilot.Core.Judging.PerformGrade grade, double score)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item)
            return false;
        if (item.BestGrade is { } best && (best > grade || best == grade && item.BestGradeScore >= score))
            return false;
        (item.BestGrade, item.BestGradeScore, item.BestGradeAt) = (grade, score, _clock.GetUtcNow());
        db.SaveChanges();
        return true;
    }

    /// <summary>The pass rule of a technique (#52); null = the default.</summary>
    public bool SetPassRule(int id, Drumpilot.Core.Practice.PassRule? rule) => Change(id, item =>
        (item.PassRuns, item.PassAccuracy, item.PassMaxMissed) = ((int?)rule?.Runs, (double?)rule?.MinAccuracy, (int?)rule?.MaxMissed));

    /// <summary>The item's own strictness (#52); null = its practice type's default.</summary>
    public bool SetStrictness(int id, Drumpilot.Core.Judging.Strictness? strictness) => Change(id, item => item.Strictness = strictness);

    /// <summary>The pass rule held at <paramref name="bpm"/> (#53): kept when it is the best clean tempo so far. Returns whether it is the new
    /// best; like a Perform grade it does not count as a change of the item.</summary>
    public bool RecordCleanTempo(int id, double bpm)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item || item.BestCleanBpm >= bpm)
            return false;
        (item.BestCleanBpm, item.BestCleanAt) = (bpm, _clock.GetUtcNow());
        db.CleanTempos.Add(new CleanTempo { LibraryItemId = id, Bpm = bpm, At = item.BestCleanAt.Value }); // #60: the tempo over time
        db.SaveChanges();
        return true;
    }

    /// <summary>The tempo a technique is practised towards (#39); null = none.</summary>
    public bool SetBpmGoal(int id, double? bpm) => Change(id, item => item.BpmGoal = bpm);

    /// <summary>Sets the tags (trimmed, without duplicates, in the library's spelling, #161); they are also written into the stored song.</summary>
    public bool SetTags(int id, IEnumerable<string> tags)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item)
            return false;
        var song = SongSerializer.FromJson(item.SongJson);
        Fill(item, song with { Metadata = song.Metadata with { Tags = CleanTags(db, tags, id) } });
        item.UpdatedAt = _clock.GetUtcNow();
        db.SaveChanges();
        return true;
    }

    /// <summary>
    /// Tags trimmed and without duplicates. Case does not count (#161): a tag the library already has keeps the spelling it was first
    /// typed in, so "rock" on a new item becomes the "Rock" of the older ones. The item itself (<paramref name="exceptId"/>) does
    /// not count, so a tag only it has can change its spelling.
    /// </summary>
    private static string[] CleanTags(DrumpilotDb db, IEnumerable<string> tags, int exceptId = 0)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var json in db.LibraryItems.AsNoTracking().Where(i => i.Id != exceptId).OrderBy(i => i.Id).Select(i => i.Tags))
            foreach (var tag in JsonSerializer.Deserialize<string[]>(json) ?? [])
                known.TryAdd(tag, tag);
        return tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(t => known.GetValueOrDefault(t, t)).ToArray();
    }

    /// <summary>The item imported from a file with this hash, or null: the same file is not imported twice (#32).</summary>
    public int? FindBySourceHash(string hash)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.LibraryItems.Where(i => i.SourceHash == hash).Select(i => (int?)i.Id).FirstOrDefault();
    }

    /// <summary>
    /// Attaches a backing track (#63): its copy in the data folder (relative path) and the name it had; null removes it. Returns the
    /// file the item had before (to delete when no other item uses it). Not a change of the item (it stays where it is in the list).
    /// </summary>
    public (bool Found, string? Previous) SetBacking(int id, string? file, string? name)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item)
            return (false, null);
        var previous = item.BackingFile;
        (item.BackingFile, item.BackingName) = (file, file is null ? null : name);
        if (file is null || previous != file)
            (item.BackingOffsetMs, item.BackingAnchors, item.BackingSpeed) = (0, null, null); // another recording: aligned anew
        db.SaveChanges();
        return (true, previous);
    }

    /// <summary>Where the song starts in its backing track, in ms (#64).</summary>
    public bool SetBackingOffset(int id, double offsetMs) => SetBackingAlignment(id, offsetMs, null);

    /// <summary>The alignment of the backing track (#64): the offset and the bars pinned to the recording (null keeps those stored).</summary>
    public bool SetBackingAlignment(int id, double offsetMs, IReadOnlyList<Drumpilot.Core.Music.BackingAnchor>? anchors, double? speed = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { BackingFile: not null } item)
            return false;
        item.BackingOffsetMs = offsetMs;
        if (anchors is not null)
            item.BackingAnchors = anchors.Count == 0 ? null : JsonSerializer.Serialize(anchors, AnchorJson);
        if (speed is { } s)
            item.BackingSpeed = Math.Abs(s - 1) < 1e-9 ? null : s;
        db.SaveChanges();
        return true;
    }

    private static readonly JsonSerializerOptions AnchorJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static List<Drumpilot.Core.Music.BackingAnchor> AnchorsOf(string? json)
    {
        if (json is null)
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<Drumpilot.Core.Music.BackingAnchor>>(json, AnchorJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The mixer of a song (#66); null goes back to the default volumes. Not a change of the item (no new "last changed").</summary>
    public bool SetMix(int id, SongMix? mix)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item)
            return false;
        item.Mix = mix is null ? null : JsonSerializer.Serialize(mix, AnchorJson);
        db.SaveChanges();
        return true;
    }

    private static SongMix? MixOf(string? json)
    {
        if (json is null)
            return null;
        try
        {
            return JsonSerializer.Deserialize<SongMix>(json, AnchorJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Plays the drumless intro before the song, or not (#142; null = not), with or without a backing track (#180; the column keeps
    /// its old name). With a backing track the pinned bars move by <paramref name="barShift"/> played bars (those that would fall
    /// before the song are dropped) and the start by <paramref name="offsetShiftMs"/>, so the song stays where it was in the recording.
    /// </summary>
    public bool SetIntro(int id, Song? intro, int barShift, double offsetShiftMs)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item)
            return false;
        item.BackingIntro = intro is null ? null : SongSerializer.ToJson(intro);
        if (item.BackingFile is null)
        {
            db.SaveChanges();
            return true;
        }
        item.BackingOffsetMs += offsetShiftMs;
        var anchors = AnchorsOf(item.BackingAnchors).Select(a => a with { Bar = a.Bar + barShift }).Where(a => a.Bar >= 0).ToList();
        item.BackingAnchors = anchors.Count == 0 ? null : JsonSerializer.Serialize(anchors, AnchorJson);
        db.SaveChanges();
        return true;
    }

    /// <summary>Whether any item uses this backing file (several songs may share one recording).</summary>
    public bool BackingInUse(string file)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.LibraryItems.Any(i => i.BackingFile == file);
    }

    /// <summary>The file an item was imported from (#62: its other instruments play along); null for items written in the editor.</summary>
    public ImportSource? Source(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.LibraryItems.AsNoTracking().Where(i => i.Id == id && i.OriginalFile != null)
            .Select(i => new ImportSource(i.SourceFileName ?? "", i.SourceFormat ?? "", i.OriginalFile!, i.SourceHash ?? "")).FirstOrDefault();
    }

    /// <summary>One item of the list, or null.</summary>
    public LibraryEntry? Find(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var practice = HistoryRepository.ItemPractice(db);
        return db.LibraryItems.AsNoTracking().Where(i => i.Id == id).AsEnumerable().Select(i => ToEntry(i) with { Practice = practice.GetValueOrDefault(i.Id) })
            .FirstOrDefault();
    }

    private bool Change(int id, Action<LibraryItem> change)
    {
        using var db = DrumpilotDb.Open(databasePath);
        if (db.LibraryItems.Find(id) is not { } item)
            return false;
        change(item);
        item.UpdatedAt = _clock.GetUtcNow();
        db.SaveChanges();
        return true;
    }

    /// <summary>The item's song, or null if it does not exist.</summary>
    public Song? Load(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.LibraryItems.AsNoTracking().Where(i => i.Id == id).Select(i => i.SongJson).FirstOrDefault() is { } json
            ? SongSerializer.FromJson(json)
            : null;
    }

    /// <summary>All items, most recently changed first.</summary>
    public IReadOnlyList<LibraryEntry> List(LibraryItemType? type = null)
    {
        using var db = DrumpilotDb.Open(databasePath);
        var query = db.LibraryItems.AsNoTracking();
        if (type is { } t)
            query = query.Where(i => i.Type == t);
        var practice = HistoryRepository.ItemPractice(db); // #57: last practised, last accuracy, practice days
        return query.OrderByDescending(i => i.UpdatedAt).AsEnumerable().Select(i => ToEntry(i) with { Practice = practice.GetValueOrDefault(i.Id) }).ToList();
    }

    public bool Delete(int id)
    {
        using var db = DrumpilotDb.Open(databasePath);
        return db.LibraryItems.Where(i => i.Id == id).ExecuteDelete() > 0;
    }

    private static LibraryEntry ToEntry(LibraryItem i)
    {
        var intro = i.BackingIntro is { } json ? SongSerializer.FromJson(json) : null;
        return new(i.Id, i.Type, i.Title, i.Artist, JsonSerializer.Deserialize<string[]>(i.Tags) ?? [], i.BpmGoal, i.OriginalTempo, i.SourceFormat,
            i.UpdatedAt, i.BestGrade)
        {
            PassRule = new Drumpilot.Core.Practice.PassRule(i.PassRuns ?? 3, i.PassAccuracy ?? 0.9, i.PassMaxMissed ?? 0),
            Strictness = i.Strictness,
            BestCleanBpm = i.BestCleanBpm,
            Origin = i.SourceItemId is { } from ? new ExcerptOrigin(from, i.SourceFirstBar ?? 0, i.SourceLastBar ?? 0) : null,
            Backing = i.BackingFile is { } file ? new BackingInfo(file, i.BackingName ?? Path.GetFileName(file), i.BackingOffsetMs)
            { Anchors = AnchorsOf(i.BackingAnchors), Speed = i.BackingSpeed ?? 1, Intro = intro } : null,
            Intro = intro,
            Mix = MixOf(i.Mix),
            IsBundled = i.IsBundled,
            BookKey = i.BookKey,
        };
    }

    private static void Fill(LibraryItem item, Song song)
    {
        item.Title = song.Metadata.Title;
        item.Artist = song.Metadata.Artist;
        item.Tags = JsonSerializer.Serialize(song.Metadata.Tags);
        item.SongJson = SongSerializer.ToJson(song);
    }
}
