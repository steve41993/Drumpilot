using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Drumpilot.Audio;

/// <summary>
/// A VST3 instrument (#110), e.g. a drum plug-in, hosted in-process through <c>vsthost.dll</c> (the VST 3 SDK's hosting classes, MIT).
/// Plug-ins are created, saved, restored and show their editor on one plug-in thread that pumps Windows messages (spike #188: Superior
/// Drummer 3 stays silent until its creating thread runs a message loop); notes and processing come from the audio thread.
/// </summary>
public sealed partial class VstPlugin : IDisposable
{
    /// <summary>The largest block the plug-in is set up for; longer buffers are processed in parts.</summary>
    public const int MaxBlock = 2048;

    private nint _handle;
    private bool _editorOpen;

    private VstPlugin(nint handle, string path, string name)
    {
        _handle = handle;
        Path = path;
        Name = name;
    }

    public string Path { get; }

    public string Name { get; }

    public int SampleRate { get; private init; }

    /// <summary>The editor window was closed by the user (raised on the plug-in thread).</summary>
    public event Action<VstPlugin>? EditorClosed;

    /// <summary>The VST3 plug-ins in the system folder (<c>%CommonProgramFiles%\VST3</c>, sub-folders included): files and bundles.</summary>
    public static IReadOnlyList<string> Installed()
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "VST3");
        var found = new List<string>();
        void Scan(string folder, int depth)
        {
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                    if (entry.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
                        found.Add(entry);
                    else if (depth < 3 && Directory.Exists(entry))
                        Scan(entry, depth + 1);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        if (Directory.Exists(root))
            Scan(root, 0);
        return [.. found.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Is the path a VST3 plug-in (a .vst3 file or bundle folder)?</summary>
    public static bool IsPlugin(string? path) => path is not null && path.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase);

    /// <summary>Loads the plug-in on the plug-in thread, restores <paramref name="state"/> (from <see cref="GetStateAsync"/>) and sets it
    /// up for stereo at the rate. Takes seconds for a big drum plug-in.</summary>
    /// <exception cref="InvalidDataException">The plug-in could not be loaded.</exception>
    [SupportedOSPlatform("windows")]
    public static Task<VstPlugin> LoadAsync(string path, int sampleRate, byte[]? state = null) => PluginThread.Run(() =>
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} is not there any more.");
        var error = new byte[512];
        nint handle;
        try
        {
            handle = Native.vh_load(path, sampleRate, MaxBlock, error, error.Length);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or SEHException)
        {
            throw new InvalidDataException($"VST3 hosting is not available: {e.Message}", e);
        }
        if (handle == 0)
            throw new InvalidDataException($"{System.IO.Path.GetFileNameWithoutExtension(path)}: {Text(error)}.");
        var name = new byte[256];
        Native.vh_name(handle, name, name.Length);
        var plugin = new VstPlugin(handle, path, Text(name) is { Length: > 0 } n ? n : System.IO.Path.GetFileNameWithoutExtension(path))
        {
            SampleRate = sampleRate,
        };
        if (state is { Length: > 0 })
            Native.vh_set_state(handle, state, state.Length);
        PluginThread.Add(plugin);
        return plugin;
    });

    private static string Text(byte[] utf8)
    {
        var end = Array.IndexOf(utf8, (byte)0);
        return Encoding.UTF8.GetString(utf8, 0, end >= 0 ? end : utf8.Length);
    }

    /// <summary>The plug-in's state (its kit, mixer …), to restore with <see cref="SetStateAsync"/> or <see cref="LoadAsync"/>.</summary>
    public Task<byte[]> GetStateAsync() => PluginThread.Run(() =>
    {
        if (_handle == 0)
            return Array.Empty<byte>();
        var size = Native.vh_get_state(_handle, null, 0);
        var state = new byte[size];
        Native.vh_get_state(_handle, state, size);
        return state;
    });

    public Task SetStateAsync(byte[] state) => PluginThread.Run(() => _handle != 0 && Native.vh_set_state(_handle, state, state.Length) != 0);

    /// <summary>Shows the plug-in's editor in a window of its own; false if it has none.</summary>
    public Task<bool> ShowEditorAsync(string title) => PluginThread.Run(() =>
    {
        _editorOpen = _handle != 0 && Native.vh_editor_show(_handle, 0, title) != 0;
        return _editorOpen;
    });

    public bool EditorOpen => Volatile.Read(ref _editorOpen);

    // Plug-in thread: has the user closed the editor?
    private void CheckEditor()
    {
        if (_editorOpen && Native.vh_editor_is_open(_handle) == 0)
        {
            _editorOpen = false;
            EditorClosed?.Invoke(this);
        }
    }

    /// <summary>Audio thread: a MIDI message (note on / off, polyphonic pressure, controller) at a frame of the next
    /// <see cref="Process"/>.</summary>
    internal void Event(int frame, int status, int data1, int data2)
    {
        if (_handle != 0)
            Native.vh_event(_handle, frame, status, data1, data2);
    }

    /// <summary>Audio thread: renders <paramref name="frames"/> (at most <see cref="MaxBlock"/>) into the buffers.</summary>
    internal bool Process(float[] left, float[] right, int frames) => _handle != 0 && Native.vh_process(_handle, left, right, frames) != 0;

    /// <summary>Unloads the plug-in on its thread. Take it off the mixer first (the audio thread must be done with it).</summary>
    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle == 0)
            return;
        PluginThread.Remove(this);
        _ = PluginThread.Run(() =>
        {
            Native.vh_unload(handle);
            return true;
        });
    }

    // One STA thread for every plug-in: their creation, state and editors, with a Windows message loop between the jobs.
    private static class PluginThread
    {
        private static readonly ConcurrentQueue<Action> Jobs = new();
        private static readonly AutoResetEvent Wake = new(false);
        private static readonly List<VstPlugin> Plugins = [];
        private static readonly Lock Gate = new();
        private static Thread? _thread;

        public static void Add(VstPlugin plugin)
        {
            lock (Gate)
                Plugins.Add(plugin);
        }

        public static void Remove(VstPlugin plugin)
        {
            lock (Gate)
                Plugins.Remove(plugin);
        }

        public static Task<T> Run<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Jobs.Enqueue(() =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            });
            Start();
            Wake.Set();
            return done.Task;
        }

        private static void Start()
        {
            lock (Gate)
            {
                if (_thread is not null)
                    return;
                _thread = new Thread(Loop) { IsBackground = true, Name = "VST3 plug-ins" };
                if (OperatingSystem.IsWindows())
                    _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }

        private static void Loop()
        {
            var handles = new[] { Wake.SafeWaitHandle.DangerousGetHandle() };
            while (true)
            {
                Native.MsgWaitForMultipleObjects(1, handles, false, 50, 0x04FF /* QS_ALLINPUT */);
                while (Native.PeekMessageW(out var message, 0, 0, 0, 1 /* PM_REMOVE */))
                {
                    Native.TranslateMessage(message);
                    Native.DispatchMessageW(message);
                }
                while (Jobs.TryDequeue(out var job))
                    job();
                VstPlugin[] plugins;
                lock (Gate)
                    plugins = [.. Plugins];
                foreach (var plugin in plugins)
                    plugin.CheckEditor();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    private static partial class Native
    {
        private const string Lib = "vsthost";

        [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
        public static partial nint vh_load(string path, double sampleRate, int maxBlock, [Out] byte[] error, int errorLength);

        [LibraryImport(Lib)]
        public static partial int vh_name(nint handle, [Out] byte[] name, int length);

        [LibraryImport(Lib)]
        public static partial void vh_event(nint handle, int frame, int status, int data1, int data2);

        [LibraryImport(Lib)]
        public static partial int vh_process(nint handle, [Out] float[] left, [Out] float[] right, int frames);

        [LibraryImport(Lib)]
        public static partial int vh_get_state(nint handle, [Out] byte[]? buffer, int capacity);

        [LibraryImport(Lib)]
        public static partial int vh_set_state(nint handle, byte[] data, int length);

        [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int vh_editor_show(nint handle, nint owner, string title);

        [LibraryImport(Lib)]
        public static partial int vh_editor_is_open(nint handle);

        [LibraryImport(Lib)]
        public static partial void vh_unload(nint handle);

        [LibraryImport("user32.dll")]
        public static partial uint MsgWaitForMultipleObjects(uint count, nint[] handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, uint milliseconds,
            uint wakeMask);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool TranslateMessage(in Message message);

        [LibraryImport("user32.dll")]
        public static partial nint DispatchMessageW(in Message message);
    }
}
