#if DEBUG
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Avalonia.Logging;
using Avalonia.Threading;

namespace Drumpilot.App.Dev;

/// <summary>
/// The app's recent problems for the dev MCP tool <c>get_log</c> (#109): Avalonia warnings and errors (binding errors, which
/// Avalonia otherwise swallows) and unhandled UI and task exceptions. A ring buffer; Debug builds only.
/// </summary>
internal static partial class DevLog
{
    private const int Capacity = 500;
    private static readonly ConcurrentQueue<Entry> Entries = new();

    public sealed record Entry(DateTime Time, string Level, string Area, string Message);

    public static void Install()
    {
        Logger.Sink = new Sink(Logger.Sink);
        Dispatcher.UIThread.UnhandledException += (_, e) => Add("Fatal", "UI thread", e.Exception.ToString());
        TaskScheduler.UnobservedTaskException += (_, e) => Add("Error", "Task", e.Exception.ToString());
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Add("Fatal", "AppDomain", e.ExceptionObject.ToString() ?? "");
    }

    public static IReadOnlyList<Entry> Read(bool clear)
    {
        var all = Entries.ToArray();
        if (clear)
            Entries.Clear();
        return all;
    }

    public static void Add(string level, string area, string message)
    {
        Entries.Enqueue(new Entry(DateTime.Now, level, area, message));
        while (Entries.Count > Capacity && Entries.TryDequeue(out _))
        {
        }
    }

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Placeholder();

    // Keeps Avalonia's own sink (trace output) and records warnings and errors.
    private sealed class Sink(ILogSink? inner) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => level >= LogEventLevel.Warning || inner?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            inner?.Log(level, area, source, messageTemplate);
            if (level >= LogEventLevel.Warning)
                Add(level.ToString(), area, $"{messageTemplate} ({source?.GetType().Name})");
        }

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            inner?.Log(level, area, source, messageTemplate, propertyValues);
            if (level < LogEventLevel.Warning)
                return;
            var index = 0;
            var message = Placeholder().Replace(messageTemplate, m => index < propertyValues.Length ? propertyValues[index++]?.ToString() ?? "null" : m.Value);
            // A null in the middle of a binding path (e.g. Selected.Title while nothing is selected) is normal: not recorded.
            if (area == LogArea.Binding && message.Contains("Value is null.", StringComparison.Ordinal))
                return;
            Add(level.ToString(), area, $"{message} ({source?.GetType().Name})");
        }
    }
}
#endif
