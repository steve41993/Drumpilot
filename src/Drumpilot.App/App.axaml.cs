using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.App.Views;
using Drumpilot.Notation;

namespace Drumpilot.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    private bool _restart;

    private static readonly System.Text.CompositeFormat RestoredFormat = System.Text.CompositeFormat.Parse(Drumpilot.App.Resources.Strings.BackupRestored);

    private static string RestoreNotePath => Path.Combine(AppPaths.DataDirectory, "restore-note.txt");

    // #88: puts a staged backup in place; what happened is noted for the library banner of the next start.
    private static void ApplyPendingRestore()
    {
        try
        {
            if (Drumpilot.Data.BackupArchive.ApplyPending(AppPaths.DataDirectory) is { } manifest)
                File.WriteAllText(RestoreNotePath, string.Format(System.Globalization.CultureInfo.CurrentCulture, RestoredFormat,
                    manifest.CreatedAt.LocalDateTime.ToString("d", System.Globalization.CultureInfo.CurrentCulture)));
        }
        catch (Exception e) when (e is Drumpilot.Data.BackupException or IOException or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            File.WriteAllText(RestoreNotePath, Drumpilot.App.Resources.Strings.BackupRestoreFailed + " " + e.Message);
        }
    }

    private static string? TakeRestoreNote()
    {
        try
        {
            if (!File.Exists(RestoreNotePath))
                return null;
            var note = File.ReadAllText(RestoreNotePath);
            File.Delete(RestoreNotePath);
            return note;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A start that took longer than this (the last one; or the first start) shows the splash (#170).</summary>
    private const int SplashAfterMs = 500;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // alphaTab's first render is slow (JIT, font metrics); do it before the user opens a notation view.
            _ = Task.Run(NotationRenderer.WarmUp);
            // #88: a restored backup that was not put in place at the last exit (e.g. a crash) goes in before anything opens the data.
            ApplyPendingRestore();
            var store = new SettingsStore(SettingsStore.DefaultPath);
            var saved = store.Load();
            ApplyTheme(saved.Theme);
            FeedbackPalette.Apply(saved.ColourBlindFeedback);
            // #170: the building below blocks the UI thread, so whether to show the splash is decided by the last start's length;
            // a start that loads a VST3 drum plug-in shows it anyway (#197).
            if (saved.LastStartMs is not { } last || last > SplashAfterMs || AudioService.StartPlugin(saved.DrumPlayback) is not null)
            {
                var splash = new Views.SplashWindow();
                splash.Show();
                // At background priority the splash is drawn first; then each step lets it draw its status.
                Avalonia.Threading.Dispatcher.UIThread.Post(() => Start(desktop, store, splash), Avalonia.Threading.DispatcherPriority.Background);
            }
            else
                Start(desktop, store, null);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop, SettingsStore store, Views.SplashWindow? splash)
    {
        var restore = TakeRestoreNote();
        // #209: the notated drums are off where you practise now; a setup from before is switched once.
        if (store.Load() is { NotatedDrumsOffOnce: false } before)
            store.Save(before.WithNotatedDrumsOffOnce());
        var commands = new CommandRegistry();
        // The library creates or migrates the database in the background (#16, #17).
        // ASIO is Windows-only; the driver is opened on its own STA thread when the audio settings are shown (#18).
        var audio = CreateAudioOutput();
        var library = new LibraryService(AppPaths.DatabasePath);
        var midi = OperatingSystem.IsWindows() ? new Drumpilot.Midi.WinMmMidiInput() : throw new PlatformNotSupportedException("Drumpilot needs Windows (WinMM).");
        var settings = new SettingsPageViewModel(store, ApplyTheme, audio, midi, new DbDeviceStore(AppPaths.DatabasePath, library.Ready));
        var viewModel = new MainWindowViewModel(settings, commands, library);
        if (splash is not null)
        {
            splash.Status = Drumpilot.App.Resources.Strings.SplashOpening;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Open(desktop, store, splash, viewModel, library, audio, restore), Avalonia.Threading.DispatcherPriority.Background);
        }
        else
            Open(desktop, store, null, viewModel, library, audio, restore);
    }

    /// <summary>The longest the window waits for a VST3 drum plug-in to load (#197); it goes on loading after.</summary>
    private static readonly TimeSpan PluginWait = TimeSpan.FromSeconds(60);

    private static readonly System.Text.CompositeFormat PluginFormat = System.Text.CompositeFormat.Parse(Drumpilot.App.Resources.Strings.SplashPlugin);

    // #197: a start with the kit heard through a VST3 instrument: the splash names it while it loads (a big kit takes a while), and the
    // window opens once it is ready, so the first hits sound.
    private static async void ShowAfterPlugin(MainWindow window, Views.SplashWindow splash, AudioService audio, Drumpilot.Audio.DrumPlaybackSettings drums)
    {
        if (AudioService.StartPlugin(drums) is { } plugin)
        {
            splash.Status = string.Format(System.Globalization.CultureInfo.CurrentCulture, PluginFormat,
                Path.GetFileNameWithoutExtension(plugin.TrimEnd('\\', '/')));
            using var waited = new CancellationTokenSource(); // the timer ends with the wait
            await Task.WhenAny(audio.WhenKitStartedAsync(), Task.Delay(PluginWait, waited.Token));
            await waited.CancelAsync();
        }
        window.Show();
    }

    private void Open(IClassicDesktopStyleApplicationLifetime desktop, SettingsStore store, Views.SplashWindow? splash, MainWindowViewModel viewModel,
        LibraryService library, Drumpilot.Audio.IAudioOutput audio, string? restore)
    {
        desktop.Exit += (_, _) =>
        {
            viewModel.Settings.AudioService.Dispose();
            viewModel.Settings.MidiService.Dispose();
            audio.Dispose();
            if (_restart)
            {
                // #88: the staged backup goes in once nothing writes the data any more; then Drumpilot starts again.
                ApplyPendingRestore();
                if (Environment.ProcessPath is { } exe)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
            }
        };
        viewModel.Settings.Backup!.Restart = () =>
        {
            _restart = true;
            desktop.Shutdown();
        };
        // The statistics count the practice time on while a run plays (once a second).
        new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => viewModel.Statistics.UpdateLive()).Start();
        var window = new MainWindow(store, viewModel);
        desktop.MainWindow = window;
        window.Opened += (_, _) =>
        {
            splash?.Close(); // the main window replaces the splash
            store.Save(store.Load() with { LastStartMs = (int)Program.Started.ElapsedMilliseconds });
        };
        if (splash is not null)
            ShowAfterPlugin(window, splash, viewModel.Settings.AudioService, store.Load().DrumPlayback); // set after the framework start, so the lifetime does not show it
        // The first library load runs once the dispatcher is up, so its results come back on the UI thread.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            _ = viewModel.Library.RefreshAsync();
            _ = viewModel.Courses.RefreshAsync();
            _ = viewModel.Statistics.RefreshAsync();
            viewModel.Library.BackupReminder = restore ?? "";
            if (restore is null)
                _ = viewModel.UpdateBackupReminderAsync();
            // A new profile (or a version with new starter content, #56) gets the bundled courses; the pages refresh on the change.
            try
            {
                await StarterContent.InstallOnceAsync(library, store);
            }
            catch (Exception e) when (e is System.Data.Common.DbException or IOException)
            {
            }
        });
        Services.ProductBridgeHost.Start(viewModel); // #69: the MCP server's write tools
#if DEBUG
        Dev.DevBridgeHost.Start(desktop, window, viewModel);
#endif
    }

    // The device output; Debug builds started by the dev tools with DRUMPILOT_SILENT_AUDIO=1 run on a silent clock instead (#91).
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "Debug builds may return the silent dev output.")]
    private static Drumpilot.Audio.IAudioOutput CreateAudioOutput()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("DRUMPILOT_SILENT_AUDIO") == "1")
            return new Dev.SilentAudioOutput();
#endif
        return OperatingSystem.IsWindows() ? new Drumpilot.Audio.AudioOutput() : throw new PlatformNotSupportedException("Drumpilot needs Windows (ASIO).");
    }

    private void ApplyTheme(AppTheme theme) => RequestedThemeVariant = theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}
