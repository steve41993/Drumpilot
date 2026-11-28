using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Drumpilot.Data;

/// <summary>The local database <c>drumpilot.db</c> (ADR-0003). The schema is versioned by EF Core migrations.</summary>
public sealed class DrumpilotDb(DbContextOptions<DrumpilotDb> options) : DbContext(options)
{
    public const string FileName = "drumpilot.db";

    public DbSet<LibraryItem> LibraryItems => Set<LibraryItem>();
    public DbSet<MappingProfileItem> MappingProfiles => Set<MappingProfileItem>();
    public DbSet<DeviceProfile> DeviceProfiles => Set<DeviceProfile>();
    public DbSet<ImportChoiceItem> ImportChoices => Set<ImportChoiceItem>();
    public DbSet<WatchedFile> WatchedFiles => Set<WatchedFile>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<CourseItem> CourseItems => Set<CourseItem>();
    public DbSet<Book> Books => Set<Book>();
    public DbSet<PracticeSession> Sessions => Set<PracticeSession>();
    public DbSet<PracticeRun> Runs => Set<PracticeRun>();
    public DbSet<RunHit> Hits => Set<RunHit>();
    public DbSet<CleanTempo> CleanTempos => Set<CleanTempo>();
    public DbSet<PracticeGoal> Goals => Set<PracticeGoal>();

    public static DrumpilotDb Open(string path) =>
        new(new DbContextOptionsBuilder<DrumpilotDb>().UseSqlite($"Data Source={path}").Options);

    /// <summary>
    /// The database to read only (#69: the MCP server's read tools, also while the app runs): repositories given this "path" open it
    /// with <c>Mode=ReadOnly</c>, so a write fails instead of changing the user's data.
    /// </summary>
    public static string ReadOnly(string path) => $"{path};Mode=ReadOnly";

    /// <summary>Creates the database (and its folder) or brings it to the latest schema.</summary>
    public static void Migrate(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var db = Open(path);
        db.Database.Migrate();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<LibraryItem>();
        item.Property(i => i.Type).HasConversion<string>().HasMaxLength(16);
        item.Property(i => i.Title).HasMaxLength(200);
        item.Property(i => i.Artist).HasMaxLength(200);
        item.Property(i => i.SourceFormat).HasMaxLength(16);
        item.Property(i => i.SourceFileName).HasMaxLength(260);
        item.Property(i => i.SourceHash).HasMaxLength(64);
        item.HasIndex(i => i.SourceHash);
        // SQLite cannot order DateTimeOffset values natively; store them as sortable UTC ticks.
        item.Property(i => i.CreatedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        item.Property(i => i.UpdatedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        item.HasIndex(i => new { i.ProfileId, i.Title });
        item.Property(i => i.BackingFile).HasMaxLength(260);
        item.Property(i => i.BackingName).HasMaxLength(260);
        item.Property(i => i.BestGrade).HasConversion<string>().HasMaxLength(2);
        item.Property(i => i.BestGradeAt).HasConversion(v => v.HasValue ? v.Value.UtcTicks : (long?)null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

        var mapping = modelBuilder.Entity<MappingProfileItem>();
        mapping.Property(m => m.Name).HasMaxLength(200);
        mapping.Property(m => m.UpdatedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));

        var device = modelBuilder.Entity<DeviceProfile>();
        device.Property(d => d.PortName).HasMaxLength(200);
        device.HasIndex(d => new { d.ProfileId, d.PortName }).IsUnique();
        device.HasOne<MappingProfileItem>().WithMany().HasForeignKey(d => d.MappingProfileId).OnDelete(DeleteBehavior.SetNull);

        var choice = modelBuilder.Entity<ImportChoiceItem>();
        choice.Property(c => c.Instrument).HasConversion<string>().HasMaxLength(32);
        choice.Property(c => c.Zone).HasConversion<string>().HasMaxLength(32);
        choice.Property(c => c.Articulation).HasConversion<string>().HasMaxLength(32);
        choice.HasIndex(c => new { c.ProfileId, c.Key }).IsUnique();

        var watched = modelBuilder.Entity<WatchedFile>();
        watched.Property(f => f.Path).HasMaxLength(1024);
        watched.Property(f => f.Hash).HasMaxLength(64);
        watched.Property(f => f.State).HasConversion<string>().HasMaxLength(16);
        watched.Property(f => f.Error).HasMaxLength(500);
        watched.Property(f => f.FirstSeen).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        watched.HasIndex(f => f.Path).IsUnique();

        // Courses (#54): deleting a course or a library item removes its exercises from the path.
        var course = modelBuilder.Entity<Course>();
        course.Property(c => c.Name).HasMaxLength(200);
        course.Property(c => c.CreatedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        var step = modelBuilder.Entity<CourseItem>();
        step.HasOne<Course>().WithMany().HasForeignKey(i => i.CourseId).OnDelete(DeleteBehavior.Cascade);
        step.HasOne<LibraryItem>().WithMany().HasForeignKey(i => i.LibraryItemId).OnDelete(DeleteBehavior.Cascade);
        step.HasIndex(i => new { i.CourseId, i.LibraryItemId }).IsUnique();
        // Books (#143): removing a book removes its courses (and their paths); the exercises stay, found again by BookKey.
        var book = modelBuilder.Entity<Book>();
        book.Property(b => b.Key).HasMaxLength(100);
        book.Property(b => b.Name).HasMaxLength(200);
        book.Property(b => b.Author).HasMaxLength(200);
        book.Property(b => b.AddedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        book.HasIndex(b => b.Key).IsUnique();
        course.HasOne<Book>().WithMany().HasForeignKey(c => c.BookId).OnDelete(DeleteBehavior.Cascade);
        item.Property(i => i.BookKey).HasMaxLength(100);

        // History (#57): a day, its runs, their hits. A deleted library item keeps its runs (for the practice time), unlinked.
        var session = modelBuilder.Entity<PracticeSession>();
        session.ToTable("Sessions");
        session.HasIndex(s => new { s.ProfileId, s.Day }).IsUnique();
        var run = modelBuilder.Entity<PracticeRun>();
        run.ToTable("Runs");
        run.Property(r => r.Title).HasMaxLength(200);
        run.Property(r => r.Difficulty).HasMaxLength(32);
        run.Property(r => r.Mode).HasConversion<string>().HasMaxLength(16);
        run.Property(r => r.Strictness).HasConversion<string>().HasMaxLength(16);
        run.Property(r => r.Grade).HasConversion<string>().HasMaxLength(2);
        run.Property(r => r.StartedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        run.Property(r => r.EndedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        run.HasOne<PracticeSession>().WithMany().HasForeignKey(r => r.SessionId).OnDelete(DeleteBehavior.Cascade);
        run.HasOne<LibraryItem>().WithMany().HasForeignKey(r => r.LibraryItemId).OnDelete(DeleteBehavior.SetNull);
        run.HasIndex(r => new { r.LibraryItemId, r.EndedAt });
        var hit = modelBuilder.Entity<RunHit>();
        hit.ToTable("Hits");
        hit.Property(h => h.Rating).HasConversion<string>().HasMaxLength(16);
        hit.Property(h => h.Reason).HasConversion<string>().HasMaxLength(24);
        hit.Property(h => h.Expected).HasConversion<string>().HasMaxLength(32);
        hit.Property(h => h.Played).HasConversion<string>().HasMaxLength(32);
        hit.Property(h => h.Zone).HasConversion<string>().HasMaxLength(32);
        hit.HasOne<PracticeRun>().WithMany().HasForeignKey(h => h.RunId).OnDelete(DeleteBehavior.Cascade);

        // The best clean tempo over time (#60): goes with its item.
        var clean = modelBuilder.Entity<CleanTempo>();
        clean.Property(c => c.At).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        clean.HasOne<LibraryItem>().WithMany().HasForeignKey(c => c.LibraryItemId).OnDelete(DeleteBehavior.Cascade);
        clean.HasIndex(c => new { c.LibraryItemId, c.At });

        // Practice goals (#61): an item's goal goes with the item.
        var goal = modelBuilder.Entity<PracticeGoal>();
        goal.ToTable("Goals");
        goal.Property(g => g.Kind).HasConversion<string>().HasMaxLength(24);
        goal.Property(g => g.Group).HasConversion<string>().HasMaxLength(16);
        goal.Property(g => g.CreatedAt).HasConversion(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
        goal.HasOne<LibraryItem>().WithMany().HasForeignKey(g => g.LibraryItemId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>Lets <c>dotnet ef migrations add</c> create the context without the app.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<DrumpilotDb>
{
    public DrumpilotDb CreateDbContext(string[] args) => DrumpilotDb.Open(DrumpilotDb.FileName);
}
