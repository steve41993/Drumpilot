using System.ComponentModel;
using System.Text.Json;
using Drumpilot.Core.Music;
using Drumpilot.DevBridge;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Drumpilot.Mcp;

/// <summary>Development tool set of the Drumpilot MCP server (#71). Needs a Debug build of the app.</summary>
[McpServerToolType]
public sealed class DevTools(AppController app)
{
    // Readable output for the assistant: no unicode escapes for "+" and similar (e.g. "Ctrl+Plus").
    private static readonly JsonSerializerOptions Indented = new(BridgeProtocol.JsonOptions)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [McpServerTool(Name = "app_start"), Description("Start the Drumpilot Debug build and wait until its dev bridge answers. Optionally build first. A clean profile uses a temporary data directory (default settings, empty library).")]
    public async Task<string> AppStart(
        [Description("Run 'dotnet build' for the app first.")] bool build = false,
        [Description("Use a temporary data directory instead of the user's real profile.")] bool cleanProfile = true,
        [Description("Run the audio engine on a silent dev clock instead of a device: no sound, no audio hardware needed (#91).")] bool silentAudio = true,
        CancellationToken ct = default)
    {
        var buildResult = build ? await app.BuildAsync(ct) + "\n" : "";
        return buildResult + await app.StartAsync(cleanProfile, silentAudio, ct);
    }

    [McpServerTool(Name = "app_stop"), Description("Close Drumpilot gracefully (kills it after 5 s) and remove a temporary profile.")]
    public Task<string> AppStop(CancellationToken ct = default) => app.StopAsync(ct);

    [McpServerTool(Name = "app_restart"), Description("Stop Drumpilot, optionally rebuild it (needed after code changes; the running exe is locked), and start it again.")]
    public async Task<string> AppRestart(bool build = true, bool cleanProfile = true, bool silentAudio = true, CancellationToken ct = default)
    {
        var stopped = await app.StopAsync(ct);
        var built = build ? await app.BuildAsync(ct) : "No build.";
        return $"{stopped}\n{built}\n{await app.StartAsync(cleanProfile, silentAudio, ct)}";
    }

    [McpServerTool(Name = "app_status", ReadOnly = true), Description("Is Drumpilot running? Current page, active shortcut scope, window state, theme, busy flag.")]
    public async Task<string> AppStatus(CancellationToken ct = default)
    {
        try
        {
            return Format(await app.Bridge.CallAsync(BridgeMethods.Status, ct: ct));
        }
        catch (BridgeUnavailableException e)
        {
            return e.Message;
        }
    }

    [McpServerTool(Name = "screenshot", ReadOnly = true), Description("PNG screenshot of the Drumpilot window or only the notation view, taken after rendering is idle.")]
    public async Task<CallToolResult> Screenshot(
        [Description("'window' (default) or 'notation'.")] string target = "window",
        CancellationToken ct = default)
    {
        var result = await CallAsync(BridgeMethods.Screenshot, new { target }, ct: ct);
        var png = Convert.FromBase64String(result.GetProperty("png").GetString()!);
        return new CallToolResult
        {
            Content =
            [
                ImageContentBlock.FromBytes(png, "image/png"),
                new TextContentBlock { Text = $"{target}: {result.GetProperty("width").GetInt32()}×{result.GetProperty("height").GetInt32()} px" },
            ],
        };
    }

    [McpServerTool(Name = "get_state", ReadOnly = true), Description("Snapshot of the UI state: status, editor settings and the notation layout (measures and every notehead with instrument, offset and position).")]
    public async Task<string> GetState(CancellationToken ct = default) => Format(await CallAsync(BridgeMethods.State, ct: ct));

    [McpServerTool(Name = "list_commands", ReadOnly = true), Description("All registered commands (id, title, shortcut, scope). Use the id with run_command.")]
    public async Task<string> ListCommands(CancellationToken ct = default) => Format(await CallAsync(BridgeMethods.Commands, ct: ct));

    [McpServerTool(Name = "run_command"), Description("Execute a registered command by id, e.g. 'navigate.3' (Editor) or 'editor.zoomIn'.")]
    public async Task<string> RunCommand(string id, CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.RunCommand, new { id }, ct: ct));

    [McpServerTool(Name = "send_key"), Description("Send a key gesture to the focused control (goes through the normal shortcut handling), e.g. 'Ctrl+D3', 'F1', 'Escape'.")]
    public async Task<string> SendKey(string gesture, CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.SendKey, new { gesture }, ct: ct));

    [McpServerTool(Name = "send_text"), Description("Type text into the focused control (text input event), e.g. '?' for the cheat sheet.")]
    public async Task<string> SendText(string text, CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.SendText, new { text }, ct: ct));

    [McpServerTool(Name = "load_song"), Description("Load a song into the editor and show it. Pass Core song JSON (as stored in the library) or the name of a sample: 'rockGrooveWithFill', 'allSymbols'.")]
    public async Task<string> LoadSong(
        [Description("Song JSON (schemaVersion 1).")] string? json = null,
        [Description("Built-in sample instead of JSON.")] string? sample = null,
        CancellationToken ct = default)
    {
        json ??= sample switch
        {
            "rockGrooveWithFill" => SongSerializer.ToJson(SampleSongs.RockGrooveWithFill()),
            "allSymbols" => SongSerializer.ToJson(SampleSongs.AllSymbols()),
            null => throw new ModelContextProtocol.McpException("Pass either json or sample."),
            _ => throw new ModelContextProtocol.McpException($"Unknown sample '{sample}'. Available: rockGrooveWithFill, allSymbols."),
        };
        return Format(await CallAsync(BridgeMethods.LoadSong, new { json }, ct: ct));
    }

    [McpServerTool(Name = "get_song", ReadOnly = true), Description("The song currently in the editor, as Core song JSON.")]
    public async Task<string> GetSong(CancellationToken ct = default) =>
        (await CallAsync(BridgeMethods.GetSong, ct: ct)).GetProperty("json").GetString()!;

    [McpServerTool(Name = "wait_until_idle", ReadOnly = true), Description("Wait until pending layout and notation renders are finished (instead of fixed sleeps).")]
    public async Task<string> WaitUntilIdle(int timeoutMs = 10_000, CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.WaitIdle, new { timeoutMs }, ct: ct));

    [McpServerTool(Name = "get_log", ReadOnly = true), Description("Recent problems in the app: Avalonia warnings and errors (e.g. binding errors, which Avalonia otherwise swallows) and unhandled UI or task exceptions.")]
    public async Task<string> GetLog(
        [Description("Empty the log after reading (to see only what a following action causes).")] bool clear = false,
        [Description("At most this many of the latest entries.")] int max = 100,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.Log, new { clear, max }, ct: ct));

    [McpServerTool(Name = "get_audio_state", ReadOnly = true), Description("Audio snapshot: output, engine (rate, buffer, latency, callbacks, clock drift), play state (count-in, loop, tempo factor, heard position), transport, mixer channels (volume, mute, solo), drum underruns and errors.")]
    public async Task<string> GetAudioState(CancellationToken ct = default) => Format(await CallAsync(BridgeMethods.AudioState, ct: ct));

    [McpServerTool(Name = "get_controls", ReadOnly = true), Description("The visible interactive controls of all app windows (popups included): type, name, label, text, value, enabled, tooltip. Use name, label or text as the target of click / set_value.")]
    public async Task<string> GetControls(
        [Description("Only controls whose type, name, label, text or tooltip contains this text.")] string? filter = null,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.Controls, new { filter }, ct: ct));

    [McpServerTool(Name = "click"), Description("Click a visible control found by name, label, text or tooltip (case-insensitive): buttons run their click handlers and command, toggles and check boxes flip, list entries get selected.")]
    public async Task<string> Click(
        [Description("x:Name, label (e.g. 'Driver'), visible text (e.g. 'Test tone') or tooltip.")] string target,
        [Description("Which match, if several (0 = first).")] int index = 0,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.Click, new { target, index }, ct: ct));

    [McpServerTool(Name = "pointer_click"), Description("A real mouse click on a visible control (found like for click): the cursor moves onto it, rests there (hover states, tooltips open), then the left button goes down and up through Windows input, so hit testing, focus, tooltips and shortcut handling apply as for a user. Moves the real mouse; Drumpilot comes to the foreground. Returns a trace of the press, the release and a button's Click with who handled them.")]
    public async Task<string> PointerClick(
        [Description("x:Name, label, visible text or tooltip.")] string target,
        [Description("Which match, if several (0 = first).")] int index = 0,
        [Description("How long the cursor rests on the control before the click, in ms (a tooltip opens after about 400 ms).")] int hoverMs = 800,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.PointerClick, new { target, index, hoverMs }, ct: ct));

    [McpServerTool(Name = "set_value"), Description("Set a visible control's value: combo box item by its text, slider number, text box text (committed as on focus loss), toggle true/false. The control is found like for click.")]
    public async Task<string> SetValue(string target, string value, int index = 0, CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.SetValue, new { target, value, index }, ct: ct));

    [McpServerTool(Name = "set_theme"), Description("Switch the app theme: 'light', 'dark' or 'system' (saved in the settings of the current profile).")]
    public async Task<string> SetTheme(string theme, CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.SetTheme, new { theme }, ct: ct));

    [McpServerTool(Name = "send_midi"), Description("Send a MIDI message into the app as if the drum kit sent it (channel 10, stamped now; no port or hardware needed): a note-on (e.g. 38 = snare in GM), poly aftertouch (cymbal choke) or a controller (CC 4 = hi-hat pedal).")]
    public async Task<string> SendMidi(
        [Description("Note number, or the controller number for 'cc'.")] int number,
        [Description("Velocity, pressure or controller value (0–127).")] int value = 100,
        [Description("'note' (default), 'aftertouch' or 'cc'.")] string kind = "note",
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.SendMidi, new { number, value, kind }, ct: ct));

    [McpServerTool(Name = "simulate_hits"), Description("While the play view plays, send every following note of the song as a kit hit, stamped from the audio clock so it is judged at exactly its time plus the pattern offset (no kit or precise timing needed). With a loop it plays round after round at the tempo of the moment (tempo trainer); the pattern then counts on over the rounds, so a pattern as long as one round sets each of its notes. Start playback first (run_command play.toggle).")]
    public async Task<string> SimulateHits(
        [Description("Comma-separated steps that cycle over the notes: an offset in ms (negative = early) with an optional velocity after @ (default 100), 'miss' (not played) or 'wrong' (another pad), e.g. '0,-45,50@120,miss,wrong'.")] string pattern = "0",
        [Description("Played bars to hit, e.g. '1' or '2-3' (1-based); empty = all from the current position.")] string? bars = null,
        [Description("Fixed offsets per instrument that replace the pattern's, e.g. 'snare=+12,kick=-5'.")] string? offsets = null,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.SimulateHits, new { pattern, bars, offsets }, ct: ct));

    [McpServerTool(Name = "midi_replay"), Description("Replay a recorded MIDI capture (CSV as in testdata/public/midi-captures) into the app with its original spacing, starting now, as if the kit played it.")]
    public async Task<string> MidiReplay(
        [Description("Capture file, absolute or relative to the repository, e.g. 'testdata/public/midi-captures/crimson2-winrt-2026-10-29.csv'.")] string file,
        [Description("Playback speed (1 = as recorded).")] double speed = 1,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.MidiReplay, new { path = Path.GetFullPath(file, app.RepositoryRoot), speed }, ct: ct));

    [McpServerTool(Name = "get_judgements", ReadOnly = true), Description("Live feedback of the play view: counters, accuracy, mean offset, streak, every judged note (bar, offset, instrument, rating, ms), wrong hits, and the run summary if it is shown.")]
    public async Task<string> GetJudgements(CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.GetJudgements, ct: ct));

    [McpServerTool(Name = "import_open"), Description("Open a music file (Guitar Pro, MusicXML, MIDI, PDF) in the import review (#38), as if picked with Ctrl+O. Returns the review: tracks with the proposed drum track, metadata, start bar, sections, sounds without a voice (must be assigned or ignored before adding), notes per voice, and the voice labels for assignments.")]
    public async Task<string> ImportOpen(
        [Description("File path, absolute or relative to the repository, e.g. 'testdata/public/import/drums-and-piano.musicxml'.")] string path,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.ImportOpen, new { path = Path.GetFullPath(path, app.RepositoryRoot) }, ct: ct));

    [McpServerTool(Name = "import_review"), Description("Change the open import review like the player would and return its state (no arguments: just the state). Only the given values change.")]
    public async Task<string> ImportReview(
        [Description("Drum track: index or name.")] string? track = null,
        [Description("Title.")] string? title = null,
        [Description("Artist.")] string? artist = null,
        [Description("'Song' or 'Technique'.")] string? type = null,
        [Description("Tags, comma separated.")] string? tags = null,
        [Description("1-based bar the song starts at (bars before it are left out).")] int? startBar = null,
        [Description("MIDI files: quantization grid (Auto, ThirtySecond, Sixteenth, Eighth, SixteenthTriplet, EighthTriplet).")] string? grid = null,
        [Description("Sound assignments 'sound=voice;…' — sound by name or MIDI key, voice by its label from 'voices' or 'ignore', e.g. 'Open Hi Conga=Tom 1; 58=ignore'.")] string? assign = null,
        [Description("Section name to preview; empty for the bars from the start.")] string? section = null,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.ImportReview, new { track, title, artist, type, tags, startBar, grid, assign, section }, ct: ct));

    [McpServerTool(Name = "backing_attach"), Description("Attach an audio file (mp3, wav, flac, m4a, ogg, wma) as the backing track of a library item (#63), as 'Attach…' in the library's detail panel does, without the file picker. Opens the library; the item is the given one or the selected one. Returns the stored backing track with its alignment offset (get_state lists it for every item). Mixer volumes, mute and solo are set with set_value('Volume Drums', '50') and click('Mute Drums') while the mixer is open (run_command play.mixer).")]
    public async Task<string> BackingAttach(
        [Description("Audio file path, absolute or relative to the repository.")] string path,
        [Description("The library item (id from get_state); omit for the selected one.")] int? itemId = null,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.BackingAttach, new { path = Path.GetFullPath(path, app.RepositoryRoot), itemId }, ct: ct));

    [McpServerTool(Name = "watch_folders"), Description("Watch folders (#121): optionally set the folders, then scan or add all ready files; returns the folders and every watched file (state ToReview / Imported / Dismissed / Error, changed flag, linked library item). Review a file with import_open(path).")]
    public async Task<string> WatchFolders(
        [Description("New watch folders separated by ';' (absolute or relative to the repository; empty string = none). Omit to keep them.")] string? folders = null,
        [Description("'scan' or 'addAllReady' (adds every new file that needs no decision). Omit to only read the state.")] string? action = null,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.Watch, new
        {
            folders = folders is null ? null : string.Join(';', folders.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(f => Path.GetFullPath(f, app.RepositoryRoot))),
            action,
        }, ct: ct));

    [McpServerTool(Name = "import_finish"), Description("Finish the import review: 'add' stores it in the library (returns the item id), 'update' replaces the library item of a changed watch-folder file (keeps its progress), 'practise' opens the play view without saving, 'discard' closes it.")]
    public async Task<string> ImportFinish(
        [Description("add, practise or discard.")] string action,
        CancellationToken ct = default) =>
        Format(await CallAsync(BridgeMethods.ImportFinish, new { action }, ct: ct));

    /// <summary>Calls the bridge; failures become <see cref="ModelContextProtocol.McpException"/> so the assistant sees the actual reason.</summary>
    private async Task<JsonElement> CallAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        try
        {
            return await app.Bridge.CallAsync(method, parameters, ct: ct);
        }
        catch (Exception e) when (e is BridgeErrorException or BridgeUnavailableException)
        {
            throw new ModelContextProtocol.McpException(e.Message, e);
        }
    }

    private static string Format(JsonElement element) => JsonSerializer.Serialize(element, Indented);
}
