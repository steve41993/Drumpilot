using Avalonia;

namespace Drumpilot.App;

internal static class Program
{
    /// <summary>Since the process started: the splash shows only when the start takes longer than half a second (#170).</summary>
    public static readonly System.Diagnostics.Stopwatch Started = System.Diagnostics.Stopwatch.StartNew();

    [STAThread]
    public static void Main(string[] args)
    {
        Started.Restart(); // the clock of the start (#170)
        // #206: a full (gen2) collection that blocks pauses every thread, the audio callback too: heard as a crackle and late hits.
        // Sustained low latency lets the runtime do gen2 work in the background while the app runs (it needs more memory for that).
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the Avalonia designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
