#if DEBUG
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Drumpilot.App.Commands;
using Drumpilot.App.Controls;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.DevBridge;

namespace Drumpilot.App.Dev;

/// <summary>
/// In-app side of the Drumpilot MCP dev tools (#71), compiled into Debug builds only. Every request runs on the UI thread.
/// See docs/dev-mcp.md for the tools built on top of it.
/// </summary>
internal sealed class DevBridgeHost
{
    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly Window _window;
    private readonly MainWindowViewModel _viewModel;

    private DevBridgeHost(IClassicDesktopStyleApplicationLifetime desktop, Window window, MainWindowViewModel viewModel)
    {
        _desktop = desktop;
        _window = window;
        _viewModel = viewModel;
    }

    public static void Start(IClassicDesktopStyleApplicationLifetime desktop, Window window, MainWindowViewModel viewModel)
    {
        DevLog.Install();
        DevAllocations.Install(); // #225: on the UI thread, to tell its allocations apart
        var host = new DevBridgeHost(desktop, window, viewModel);
        var server = new BridgeServer(host.HandleAsync);
        desktop.ShutdownRequested += (_, _) => _ = server.DisposeAsync().AsTask();
    }

    private Task<JsonElement> HandleAsync(BridgeRequest request, CancellationToken ct) => request.Method switch
    {
        // Waiting must not block the UI thread, so it polls from the bridge thread.
        BridgeMethods.WaitIdle => WaitIdleAsync(Param(request, "timeoutMs")?.GetInt32() ?? 10_000, ct),
        BridgeMethods.Screenshot => ScreenshotAsync(Param(request, "target")?.GetString() ?? "window", ct),
        // A real click (#191): the cursor rests on the control while the UI thread runs, so it is driven from the bridge thread.
        BridgeMethods.PointerClick => PointerClickAsync(request, ct),
        // Opening and adding wait for the library (database thread), so they run as async work on the UI thread.
        BridgeMethods.ImportOpen => Dispatcher.UIThread.InvokeAsync(async () => BridgeProtocol.ToElement(await DevImport.OpenAsync(_viewModel, Required(request, "path")))),
        BridgeMethods.ImportFinish => Dispatcher.UIThread.InvokeAsync(async () => BridgeProtocol.ToElement(await DevImport.FinishAsync(_viewModel, Required(request, "action")))),
        // #163: a recording for the selected library item without the file picker (the library page opens first).
        BridgeMethods.BackingAttach => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            _viewModel.NavigateTo(_viewModel.Library);
            if (Param(request, "itemId")?.GetInt32() is { } id)
                _viewModel.Library.Selected = _viewModel.Library.Items.FirstOrDefault(i => i.Id == id) ?? throw new ArgumentException($"No library item {id} in the list.");
            if (_viewModel.Library.Selected is not { } row)
                throw new InvalidOperationException("No library item is selected.");
            await _viewModel.Library.AttachBackingAsync(Required(request, "path"));
            var entry = await _viewModel.LibraryService.FindAsync(row.Id);
            return BridgeProtocol.ToElement(new
            {
                ItemId = row.Id, row.Title, Error = _viewModel.Library.BackingStatus,
                Backing = entry?.Backing is { } b ? new { b.Name, b.File, b.OffsetMs, b.Speed } : null,
            });
        }),
        BridgeMethods.Watch => Dispatcher.UIThread.InvokeAsync(async () => BridgeProtocol.ToElement(await DevImport.WatchAsync(_viewModel, Param(request, "folders")?.GetString(), Param(request, "action")?.GetString()))),
        _ =>Dispatcher.UIThread.InvokeAsync(() => HandleOnUiThread(request)).GetTask(),
    };

    private async Task<JsonElement> PointerClickAsync(BridgeRequest request, CancellationToken ct) =>
        BridgeProtocol.ToElement(await DevPointer.ClickAsync(_desktop.Windows, Required(request, "target"), Param(request, "index")?.GetInt32() ?? 0,
            Param(request, "hoverMs")?.GetInt32() ?? 800, ct));

    private JsonElement HandleOnUiThread(BridgeRequest request)
    {
        switch (request.Method)
        {
            case BridgeMethods.Status:
                return BridgeProtocol.ToElement(Status());
            case BridgeMethods.State:
                return BridgeProtocol.ToElement(State());
            case BridgeMethods.Commands:
                return BridgeProtocol.ToElement(_viewModel.Commands.Commands.Select(c => new
                {
                    c.Id, c.Title, Gesture = c.GestureText, Alternatives = c.Gestures.Skip(1).Select(CommandRegistry.Format), Scope = c.Scope.ToString(),
                }));
            case BridgeMethods.RunCommand:
            {
                var id = Param(request, "id")?.GetString() ?? throw new ArgumentException("Parameter 'id' is required.");
                var command = _viewModel.Commands.Commands.FirstOrDefault(c => c.Id == id)
                              ?? throw new ArgumentException($"Unknown command '{id}'. Use list_commands.");
                command.Execute();
                return BridgeProtocol.ToElement(new { Executed = id, Page = _viewModel.CurrentPage.Title });
            }
            case BridgeMethods.SendKey:
            {
                var gesture = KeyGesture.Parse(Param(request, "gesture")?.GetString() ?? throw new ArgumentException("Parameter 'gesture' is required."));
                // Down and up, as a real key press: a focused button reacts to the key-up of Space (#115).
                var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers };
                var target = Target();
                target.RaiseEvent(args);
                target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = gesture.Key, KeyModifiers = gesture.KeyModifiers });
                return BridgeProtocol.ToElement(new { args.Handled, Page = _viewModel.CurrentPage.Title });
            }
            case BridgeMethods.SendText:
            {
                var args = new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = Param(request, "text")?.GetString() ?? "" };
                Target().RaiseEvent(args);
                return BridgeProtocol.ToElement(new { args.Handled });
            }
            case BridgeMethods.LoadSong:
            {
                var song = SongSerializer.FromJson(Param(request, "json")?.GetString() ?? throw new ArgumentException("Parameter 'json' is required."));
                var editor = Editor();
                editor.Load(song);
                _viewModel.SelectedItem = _viewModel.Items.First(i => i.Page == editor);
                return BridgeProtocol.ToElement(new { Loaded = song.Metadata.Title, Measures = song.Measures.Count });
            }
            case BridgeMethods.GetSong:
                return BridgeProtocol.ToElement(new { Json = SongSerializer.ToJson(Editor().Song) });
            case BridgeMethods.Log:
                return BridgeProtocol.ToElement(DevLog.Read(Param(request, "clear")?.GetBoolean() ?? false)
                    .TakeLast(Param(request, "max")?.GetInt32() ?? 100));
            case BridgeMethods.AudioState:
                return BridgeProtocol.ToElement(AudioState());
            case BridgeMethods.Controls:
            {
                var filter = Param(request, "filter")?.GetString();
                return BridgeProtocol.ToElement(DevControls.Visible(_desktop.Windows).Select(DevControls.Describe)
                    .Where(i => filter is null || new[] { i.Type, i.Name, i.Label, i.Text, i.ToolTip }.Any(s => s?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)));
            }
            case BridgeMethods.Click:
            {
                var control = DevControls.Find(_desktop.Windows, Required(request, "target"), Param(request, "index")?.GetInt32() ?? 0);
                return BridgeProtocol.ToElement(new { Result = DevControls.Click(control), Page = _viewModel.CurrentPage.Title });
            }
            case BridgeMethods.SetValue:
            {
                var control = DevControls.Find(_desktop.Windows, Required(request, "target"), Param(request, "index")?.GetInt32() ?? 0);
                return BridgeProtocol.ToElement(new { Result = DevControls.SetValue(control, Required(request, "value")) });
            }
            case BridgeMethods.ImportReview:
                return BridgeProtocol.ToElement(DevImport.Review(_viewModel, Param(request, "track")?.GetString(), Param(request, "title")?.GetString(),
                    Param(request, "artist")?.GetString(), Param(request, "type")?.GetString(), Param(request, "tags")?.GetString(),
                    Param(request, "startBar") is { ValueKind: JsonValueKind.Number } bar ? bar.GetInt32() : null, Param(request, "grid")?.GetString(),
                    Param(request, "assign")?.GetString(), Param(request, "section")?.GetString()));
            case BridgeMethods.SetTheme:
                _viewModel.Settings.Theme = Enum.Parse<AppTheme>(Required(request, "theme"), ignoreCase: true);
                return BridgeProtocol.ToElement(new { Theme = _viewModel.Settings.Theme.ToString() });
            case BridgeMethods.SendMidi:
            {
                // As if the kit sent it (#91): goes through the MIDI service like a real message, stamped now.
                var number = Param(request, "number")?.GetInt32() ?? throw new ArgumentException("Missing parameter 'number'.");
                var value = Param(request, "value")?.GetInt32() ?? 100;
                var status = (Param(request, "kind")?.GetString() ?? "note") switch
                {
                    "note" => 0x99,
                    "aftertouch" => 0xA9,
                    "cc" => 0xB9,
                    var kind => throw new ArgumentException($"Unknown kind '{kind}'. Use note, aftertouch or cc."),
                };
                var message = new Drumpilot.Midi.MidiMessage(Stopwatch.GetTimestamp(), (byte)status, (byte)number, (byte)value);
                _viewModel.Settings.MidiService.Inject(message);
                return BridgeProtocol.ToElement(new { Sent = $"{message.Kind} {number} {value}", Port = _viewModel.Settings.MidiService.OpenPort });
            }
            case BridgeMethods.SimulateHits:
                return BridgeProtocol.ToElement(new
                {
                    Started = HitSimulator.Start(_viewModel.Play, _viewModel.Settings.MidiService, Param(request, "pattern")?.GetString() ?? "0",
                        Param(request, "bars")?.GetString(), Param(request, "offsets")?.GetString()),
                });
            case BridgeMethods.MidiReplay:
                return BridgeProtocol.ToElement(new
                {
                    Started = HitSimulator.Replay(_viewModel.Settings.MidiService, Required(request, "path"), Param(request, "speed")?.GetDouble() ?? 1),
                });
            case BridgeMethods.GetJudgements:
                return BridgeProtocol.ToElement(Judgements());
            case BridgeMethods.Shutdown:
                Dispatcher.UIThread.Post(() => _desktop.Shutdown());
                return BridgeProtocol.ToElement(new { ShuttingDown = true });
            default:
                throw new ArgumentException($"Unknown method '{request.Method}'.");
        }
    }

    private object Status() => new
    {
        Pid = Environment.ProcessId,
        Version = AppInfo.FullVersion, // #172
        AppInfo.BuildId, // #202
        Page = _viewModel.CurrentPage.Title,
        Scope = _viewModel.ActiveScope.ToString(),
        WindowState = _window.WindowState.ToString(),
        Width = _window.Bounds.Width,
        Height = _window.Bounds.Height,
        CheatSheetOpen = _viewModel.IsCheatSheetOpen,
        Theme = Application.Current?.ActualThemeVariant.ToString(),
        Busy = IsBusy(),
        // Where keys and typed text go (send_key, send_text): type#name and the nearest named ancestor (#161).
        Focus = _window.FocusManager?.GetFocusedElement() is Control focused
            ? $"{focused.GetType().Name}{(string.IsNullOrEmpty(focused.Name) ? "" : "#" + focused.Name)}"
              + (focused.GetLogicalAncestors().OfType<Control>().FirstOrDefault(a => !string.IsNullOrEmpty(a.Name)) is { } named ? $" in {named.GetType().Name}#{named.Name}" : "")
            : null,
    };

    private object State()
    {
        var notation = NotationViews().FirstOrDefault();
        var layout = notation?.Layout;
        return new
        {
            Status = Status(),
            Editor = _viewModel.CurrentPage is EditorPageViewModel e
                ? new { e.Zoom, Song = e.Song.Metadata.Title, Measures = e.Song.Measures.Count, Bar = e.MeasureIndex + 1, e.CursorRow, e.CursorStep, e.IsDirty, e.SelectionText, e.LibraryItemId, e.IsRecording, e.RecordStatus }
                : null,
            Library = _viewModel.CurrentPage is LibraryPageViewModel l
                ? new
                {
                    l.AllText,
                    // #163: the backing track and its alignment (offset, speed, pinned bars) of each item
                    Items = l.Items.Select(i => new
                    {
                        i.Id, i.Title, Type = i.TypeText, i.Entry.Tags,
                        Backing = i.Entry.Backing is { } b ? new { b.Name, b.OffsetMs, b.Speed, Anchors = b.Anchors.Count } : null,
                    }),
                    Selected = l.Selected?.Title, l.EmptyText, l.BackingStatus,
                }
                : null,
            Notation = layout is null
                ? null
                : new
                {
                    layout.Width,
                    layout.Height,
                    Measures = layout.Measures.Select(m => new { m.MeasureIndex, m.Bounds.X, m.Bounds.Y, m.Bounds.Width, m.Bounds.Height }),
                    BeatCount = layout.Beats.Count,
                    Annotations = layout.Annotations.Select(a => new { Kind = a.Kind.ToString(), a.Text, Measure = a.MeasureIndex, a.Offset, a.X, a.Y }),
                    Notes = layout.Notes.Select(n => new
                    {
                        Measure = n.Note.MeasureIndex,
                        n.Note.Note.Offset,
                        Instrument = n.Note.Note.Instrument.ToString(),
                        Zone = n.Note.Note.Zone.ToString(),
                        Dynamic = n.Note.Note.Dynamic.ToString(),
                        Articulation = n.Note.Note.Articulation.ToString(),
                        n.Head.X,
                        n.Head.Y,
                        n.Head.Width,
                        n.Head.Height,
                    }),
                },
        };
    }

    // Engine, transport, mixer and the audio service's play state in one snapshot (#109).
    private object AudioState()
    {
        var audio = _viewModel.Settings.AudioService;
        var engine = audio.Engine;
        var transport = engine?.Transport.State;
        var position = audio.HeardPosition();
        return new
        {
            Output = new SettingsStore(SettingsStore.DefaultPath).Load().Audio.Driver ?? Audio.AudioOutputSettings.WindowsDefault + " (none chosen)",
            EngineRunning = engine is not null,
            audio.EngineStatus?.SampleRate,
            audio.EngineStatus?.BufferSize,
            OutputLatencyMs = audio.EngineStatus?.OutputLatencyMs,
            Buffers = engine?.Buffers,
            DriftPpm = engine is null ? (double?)null : Math.Round(engine.Clock.DriftPpm, 1),
            audio.IsPlaying,
            Preparing = audio.IsPreparing ? new { Step = audio.PreparationStep.ToString(), audio.PreparingName, audio.CanSkipPreparing } : null, // #234
            audio.OutputFailed,
            audio.IsCountingIn,
            audio.IsLooping,
            audio.TempoFactor,
            Song = audio.Song?.Metadata.Title,
            HeardTick = Math.Round(position.Tick, 1),
            position.CountInBeat,
            Transport = transport is null ? null : new
            {
                transport.Playing,
                SongFrame = engine!.Transport.Position,
                Seconds = Math.Round(engine.Transport.Seconds, 3),
                Ticks = Math.Round(engine.Transport.Ticks, 1),
                Loop = transport.IsLooping ? new { transport.LoopStart, transport.LoopEnd } : null,
                Bpm = transport.TempoMap.TempoAt(0),
            },
            Mixer = engine?.Mixer.Channels.Select(c => new { c.Name, Volume = Math.Round(c.Volume, 2), c.Muted, c.Solo, c.IgnoresSolo,
                AvgRenderMs = Math.Round(c.AverageRenderMs, 3), MaxRenderMs = Math.Round(c.MaxRenderMs, 3), c.AllocatedBytes }), // #206
            // #206: since the last play started: how the audio callbacks kept up, and the process's GC and settings reads.
            Performance = engine is null ? null : new
            {
                engine.Stats.Blocks,
                BudgetMs = audio.EngineStatus is { } status ? Math.Round(1000.0 * status.BufferSize / status.SampleRate, 2) : (double?)null,
                AvgRenderMs = Math.Round(engine.Stats.AverageRenderMs, 3),
                MaxRenderMs = Math.Round(engine.Stats.MaxRenderMs, 3),
                engine.Stats.Overruns,
                engine.Stats.LateCallbacks,
                MaxGapMs = Math.Round(engine.Stats.MaxGapMs, 2),
                AudioThreadAllocatedBytes = engine.Stats.AllocatedBytes,
                engine.Stats.AllocatingBlocks,
                Process = audio.Measured(),
                Allocations = DevAllocations.Current?.TakeWindow(), // #225: by type, since the previous get_audio_state
                // #226: every late or overrunning block since the play started, with the collections just before it.
                Glitches = new
                {
                    Count = engine.Stats.Glitches,
                    WithGc = engine.Stats.GlitchesWithGc,
                    // Of the ones kept: those that cut into sound (a gap in silence is not heard).
                    Audible = engine.Stats.RecentGlitches().Count(g => g.Audible),
                    // By 15 s of the song: where in it the glitches come, and how many had a collection just before.
                    BySongPart = engine.Stats.RecentGlitches().Where(g => !double.IsNaN(g.SongSeconds))
                        .GroupBy(g => (int)Math.Floor(g.SongSeconds / 15) * 15).OrderBy(p => p.Key)
                        .Select(p => new { From = p.Key, Count = p.Count(), WithGc = p.Count(g => g.Collections > 0), Audible = p.Count(g => g.Audible),
                            MaxGapMs = Math.Round(p.Max(g => g.GapMs), 1), MaxRenderMs = Math.Round(p.Max(g => g.RenderMs), 1) }),
                    Latest = engine.Stats.RecentGlitches().TakeLast(40).Select(g => new
                    {
                        Seconds = Math.Round(g.Seconds, 2),
                        SongSeconds = double.IsNaN(g.SongSeconds) ? (double?)null : Math.Round(g.SongSeconds, 2),
                        GapMs = Math.Round(g.GapMs, 2), RenderMs = Math.Round(g.RenderMs, 2),
                        g.Gen0, g.Gen1, g.Gen2, GcPauseMs = Math.Round(g.GcPauseMs, 2),
                        g.Audible,
                    }),
                },
            },
            Backing = audio.Backing is { } backing ? new { backing.OffsetMs, backing.Silent, backing.Factor, backing.Preparing, Seconds = Math.Round(backing.Duration.TotalSeconds, 3), SameSong = ReferenceEquals(audio.Song, audio.BackingSong),
                backing.HasDrumless, DrumLevel = Math.Round(backing.DrumLevel, 3),
                Stretching = audio.BackingPreparing, StretchProgress = Math.Round(audio.BackingProgress, 3) } : null, // #157, #190
            audio.DrumUnderruns,
            audio.Error,
        };
    }

    private async Task<JsonElement> WaitIdleAsync(int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            // Let pending layout/render work run first, then check the notation views.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct);
            if (!await Dispatcher.UIThread.InvokeAsync(IsBusy))
                return BridgeProtocol.ToElement(new { Idle = true, WaitedMs = sw.ElapsedMilliseconds });
            await Task.Delay(25, ct).ConfigureAwait(false);
        }
        return BridgeProtocol.ToElement(new { Idle = false, WaitedMs = sw.ElapsedMilliseconds });
    }

    private async Task<JsonElement> ScreenshotAsync(string target, CancellationToken ct)
    {
        await WaitIdleAsync(10_000, ct).ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Visual visual = target switch
            {
                "window" => _window,
                "notation" => NotationViews().FirstOrDefault() ?? throw new ArgumentException("No notation view is visible."),
                _ => throw new ArgumentException($"Unknown target '{target}' (use 'window' or 'notation')."),
            };
            var scaling = TopLevel.GetTopLevel(visual)?.RenderScaling ?? 1.0;
            var size = new PixelSize(Math.Max(1, (int)(visual.Bounds.Width * scaling)), Math.Max(1, (int)(visual.Bounds.Height * scaling)));
            using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
            bitmap.Render(visual);
            using var stream = new MemoryStream();
            bitmap.Save(stream, new PngBitmapEncoderOptions());
            return BridgeProtocol.ToElement(new { Png = Convert.ToBase64String(stream.ToArray()), size.Width, size.Height });
        });
    }

    // Live feedback and the run summary of the play view (#29, #30), for scripted checks (#91).
    private object Judgements()
    {
        var f = _viewModel.Play.Feedback;
        var s = _viewModel.Play.Summary;
        return new
        {
            f.IsActive,
            Counters = new { f.Missed, f.Early, f.Perfect, f.Late, f.Wrong },
            f.AccuracyText,
            f.OffsetText,
            f.Streak,
            Notes = f.Notes.OrderBy(n => n.Key.MeasureIndex).ThenBy(n => n.Key.Note.Offset).ThenBy(n => n.Key.Note.Instrument)
                .Select(n => new { Bar = n.Key.MeasureIndex + 1, n.Key.Note.Offset, Instrument = n.Key.Note.Instrument.ToString(), Rating = n.Value.Rating.ToString(), n.Value.OffsetMs }),
            WrongHits = f.WrongHits.Select(w => new { w.Tick, Instrument = w.Instrument?.ToString() }),
            // #162: every hit as played with its strength, and the bars the play view shows for the row being played.
            Strokes = f.Strokes.Select(s => new { s.Tick, Instrument = s.Instrument?.ToString(), s.Velocity, Rating = s.Rating.ToString(), s.OffsetMs }),
            StrengthBars = _window.GetVisualDescendants().OfType<Views.PlayPageView>().FirstOrDefault()?.StrengthBars
                .Select(b => new { b.Left, b.Y, b.Length, Colour = b.Colour.ToString() }),
            Summary = s is null ? null : new
            {
                s.AccuracyText, s.ScoreText, s.MeanText, s.SpreadText, s.NotesText,
                Counts = new { s.Perfect, s.Early, s.Late, s.Missed, s.Wrong },
                Groups = s.Groups.Select(g => new { g.Name, g.AccuracyText, g.MeanText, g.SpreadText }),
                s.TodayText,
            },
        };
    }

    private bool IsBusy() => NotationViews().Any(v => v.IsBusy) || _viewModel.Library.IsLoading || _viewModel.Courses.IsLoading || _viewModel.Statistics.IsLoading || _viewModel.LibraryService.IsBusy || _viewModel.Settings.Audio.IsBusy || _viewModel.Settings.AudioService.IsBusy || _viewModel.Settings.AudioService.IsPreparing || _viewModel.Settings.MidiService.IsBusy
        || _viewModel.Align.IsAligning;

    private IEnumerable<NotationView> NotationViews() => _window.GetVisualDescendants().OfType<NotationView>();

    private EditorPageViewModel Editor() =>
        _viewModel.Items.Select(i => i.Page).OfType<EditorPageViewModel>().Single();

    private Interactive Target() => _window.FocusManager?.GetFocusedElement() as Interactive ?? _window;

    private static string Required(BridgeRequest request, string name) =>
        Param(request, name)?.GetString() ?? throw new ArgumentException($"Parameter '{name}' is required.");

    private static JsonElement? Param(BridgeRequest request, string name) =>
        request.Params is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) ? value : null;
}
#endif
