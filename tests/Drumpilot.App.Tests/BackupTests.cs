using System.Globalization;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Data;

namespace Drumpilot.App.Tests;

/// <summary>#88: Settings → Library → Backup.</summary>
public sealed class BackupTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 18, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly StubDialogs _dialogs = new();
    private readonly SettingsStore _store;
    private readonly BackupViewModel _backup;
    private DateTimeOffset _now = Now;

    public BackupTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        DrumpilotDb.Migrate(Path.Combine(_dir, DrumpilotDb.FileName));
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _backup = new BackupViewModel(_store, _dialogs, _dir, () => _now);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private string Zip => Path.Combine(_dir, "backup.zip");

    [Fact]
    public async Task A_backup_is_made_and_remembered()
    {
        _backup.LastBackupText.ShouldBe("No backup yet");
        _backup.SuggestedFileName.ShouldBe("Drumpilot backup 2026-11-30.zip");
        var made = false;
        _backup.BackupMade += (_, _) => made = true;
        await _backup.BackupAsync(Zip);
        File.Exists(Zip).ShouldBeTrue();
        made.ShouldBeTrue();
        _backup.LastBackupText.ShouldBe("Last backup: today");
        _store.Load().Backup.LastBackupAt.ShouldBe(Now);
        _backup.Status.ShouldBe("Backup saved: " + Zip);
    }

    [Fact]
    public async Task A_restore_asks_stages_and_restarts()
    {
        await _backup.BackupAsync(Zip);
        var restarted = 0;
        _backup.Restart = () => restarted++;

        _dialogs.Answer = DialogChoice.Cancel;
        await _backup.RestoreAsync(Zip);
        (restarted, File.Exists(Path.Combine(_dir, BackupArchive.PendingName))).ShouldBe((0, false));
        _dialogs.Asked.Single().Message.ShouldStartWith("Restore the backup of 11/30/2026");

        _dialogs.Answer = DialogChoice.Primary;
        await _backup.RestoreAsync(Zip);
        (restarted, File.Exists(Path.Combine(_dir, BackupArchive.PendingName))).ShouldBe((1, true));
    }

    [Fact]
    public async Task Another_file_is_not_restored()
    {
        var other = Path.Combine(_dir, "notes.zip");
        File.WriteAllText(other, "not a zip");
        await _backup.RestoreAsync(other);
        _backup.Status.ShouldStartWith("The file is not a Drumpilot backup");
        _dialogs.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_library_reminds_after_the_set_days()
    {
        var firstRun = Now.AddDays(-40);
        _backup.ReminderText(null).ShouldBe(""); // nothing practised yet
        _backup.ReminderText(firstRun).ShouldBe("You have not made a backup yet.");
        _backup.ReminderText(Now.AddDays(-3)).ShouldBe("");

        await _backup.BackupAsync(Zip);
        _now = Now.AddDays(34);
        _backup.ReminderText(firstRun).ShouldBe("Your last backup was 34 days ago.");
        _backup.ReminderDays = 0; // never
        _backup.ReminderText(firstRun).ShouldBe("");
        _store.Load().Backup.ReminderDays.ShouldBe(0);
    }
}
