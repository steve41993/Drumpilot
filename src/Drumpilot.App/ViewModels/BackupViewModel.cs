using System.Globalization;
using System.Reflection;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Drumpilot.App.Resources;
using Drumpilot.App.Services;
using Drumpilot.Data;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// Settings → Library → Backup (#88): back up everything into one file, restore one (applied when Drumpilot restarts), when the last
/// backup was made and after how many days the library reminds of the next.
/// </summary>
public sealed partial class BackupViewModel : ObservableObject
{
    private static readonly CompositeFormat LastFormat = CompositeFormat.Parse(Strings.BackupLast);
    private static readonly CompositeFormat SavedFormat = CompositeFormat.Parse(Strings.BackupSaved);
    private static readonly CompositeFormat RestoreMessageFormat = CompositeFormat.Parse(Strings.BackupRestoreMessage);
    private static readonly CompositeFormat ReminderFormat = CompositeFormat.Parse(Strings.BackupReminder);
    private static readonly CompositeFormat FileNameFormat = CompositeFormat.Parse(Strings.BackupFileName);

    private readonly SettingsStore _store;
    private readonly IDialogs _dialogs;
    private readonly string _dataDirectory;
    private readonly Func<DateTimeOffset> _now;

    public BackupViewModel(SettingsStore store, IDialogs dialogs, string dataDirectory, Func<DateTimeOffset>? now = null)
    {
        _store = store;
        _dialogs = dialogs;
        _dataDirectory = dataDirectory;
        _now = now ?? (() => DateTimeOffset.Now);
        _reminderDays = store.Load().Backup.ReminderDays;
    }

    public static string AppVersion { get; } =
        typeof(BackupViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "dev";

    /// <summary>Restarts Drumpilot (set by the app): a staged restore is applied in between.</summary>
    public Action? Restart { get; set; }

    /// <summary>Raised after a backup was made (the library's reminder goes away).</summary>
    public event EventHandler? BackupMade;

    public DateTimeOffset? LastBackupAt => _store.Load().Backup.LastBackupAt;

    /// <summary>"Last backup: today", "Last backup: 3 days ago", "No backup yet".</summary>
    public string LastBackupText => LastBackupAt is { } at
        ? string.Format(CultureInfo.CurrentCulture, LastFormat, LibraryRow.Ago(at.LocalDateTime, _now().LocalDateTime))
        : Strings.BackupNever;

    /// <summary>"Drumpilot backup 2026-11-06.zip" for the save dialog.</summary>
    public string SuggestedFileName => string.Format(CultureInfo.InvariantCulture, FileNameFormat, _now().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>After how many days without a backup the library reminds (0 = never).</summary>
    [ObservableProperty]
    private decimal? _reminderDays;

    partial void OnReminderDaysChanged(decimal? value)
    {
        var settings = _store.Load();
        _store.Save(settings with { Backup = settings.Backup with { ReminderDays = (int)(value ?? 0) } });
    }

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private bool _isBusy;

    public async Task BackupAsync(string zipPath)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => BackupArchive.Create(_dataDirectory, zipPath, AppVersion, new Clock(_now)));
            var settings = _store.Load();
            _store.Save(settings with { Backup = settings.Backup with { LastBackupAt = _now() } });
            OnPropertyChanged(nameof(LastBackupText));
            Status = string.Format(CultureInfo.CurrentCulture, SavedFormat, zipPath);
            BackupMade?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Status = Strings.BackupFailed + " " + e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Checks the backup, asks, stages it and restarts Drumpilot, which puts it in place before it opens anything.</summary>
    public async Task RestoreAsync(string zipPath)
    {
        BackupManifest manifest;
        try
        {
            manifest = await Task.Run(() => BackupArchive.Check(zipPath));
        }
        catch (BackupException e)
        {
            Status = e.Message;
            return;
        }
        var message = string.Format(CultureInfo.CurrentCulture, RestoreMessageFormat,
            manifest.CreatedAt.LocalDateTime.ToString("d", CultureInfo.CurrentCulture), manifest.AppVersion);
        if (await _dialogs.AskAsync(new DialogRequest(Strings.BackupRestoreTitle, message, Strings.BackupRestoreConfirm, null, Strings.DialogCancel))
            != DialogChoice.Primary)
            return;
        try
        {
            await Task.Run(() => BackupArchive.Stage(zipPath, _dataDirectory));
        }
        catch (Exception e) when (e is BackupException or IOException or UnauthorizedAccessException)
        {
            Status = e.Message;
            return;
        }
        Status = Strings.BackupRestarting;
        Restart?.Invoke();
    }

    private sealed class Clock(Func<DateTimeOffset> now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now().ToUniversalTime();
    }

    /// <summary>The library's reminder (#88): "Your last backup was 34 days ago."; empty when none is due.</summary>
    /// <param name="practisedSince">The first stored run; a profile without practice is not reminded.</param>
    public string ReminderText(DateTimeOffset? practisedSince)
    {
        var days = (int)(ReminderDays ?? 0);
        if (days <= 0 || practisedSince is not { } since)
            return "";
        var now = _now();
        if (LastBackupAt is { } last)
            return (now - last).TotalDays >= days ? string.Format(CultureInfo.CurrentCulture, ReminderFormat, (int)(now - last).TotalDays) : "";
        return (now - since).TotalDays >= days ? Strings.BackupReminderNever : "";
    }
}
