# Drumpilot MCP server: dev tools

One MCP server (`src/Drumpilot.Mcp`, official C# SDK `ModelContextProtocol`) with two tool sets:
- **Dev tools** (#71, this document): let an AI assistant such as Claude Code drive and inspect the running app during development.
- **Product tools** (#69, [mcp-product.md](mcp-product.md)): the player's library, courses and practice for an assistant, and a few
  changes (tags, a new exercise, a book import).

```
Claude Code ──stdio──> Drumpilot.Mcp (launcher + tools) ──named pipe "Drumpilot.DevBridge.v1"──> DevBridgeHost (inside the app, Debug only)
```

## Setup
```powershell
dotnet build Drumpilot.slnx            # the app's Debug build is what the tools start
./tools/publish-mcp.ps1                  # publishes the server to .tools/drumpilot-mcp.next (git-ignored)
```
`.mcp.json` registers the server as `drumpilot` for Claude Code; it starts `tools/run-mcp.cmd` (in the JSON
with four backslashes: Claude Code unescapes the path once more, and a single `\r` would become a carriage return; seen in its
MCP log under `%LOCALAPPDATA%\claude-cli-nodejs\Cache\<project>\mcp-logs-drumpilot`), which swaps a freshly
published `.tools/drumpilot-mcp.next` into `.tools/drumpilot-mcp` before starting it. So after changing the server code:
run `publish-mcp.ps1` (works while the server runs), then reconnect it with `/mcp`. If an old server still holds its files,
the swap waits for the next start. The published copy lives outside `bin/`, so a running server never blocks normal builds.

## Safety
- The in-app bridge (`src/Drumpilot.App/Dev/DevBridgeHost.cs`) is compiled into **Debug builds only** (`#if DEBUG` and a Debug-only project reference).
- The named pipe is restricted to the current Windows user.
- `app_start` uses a **clean temporary profile** by default (`DRUMPILOT_DATA_DIR`), so the user's real settings and library stay untouched.
  Like every new profile, it gets the starter courses (#56) on its first start.
- It also runs on a **silent audio clock** by default (`DRUMPILOT_SILENT_AUDIO=1`, Debug builds only, #91): `SilentAudioOutput` pulls the
  audio engine in real time and drops the samples, so playback, the cursor and judging run as with a device, but nothing is heard and
  no audio hardware is needed. `silentAudio=false` uses the real output (sound!).

## Tools
| Tool | What it does |
|---|---|
| `app_start(build?, cleanProfile?, silentAudio?)` | Optionally builds, starts the Debug app and waits until the bridge answers (≈ 2 s) |
| `app_stop` | Graceful shutdown (kill after 5 s); removes the temporary profile |
| `app_restart(build?, cleanProfile?, silentAudio?)` | Stop, rebuild (the running exe is locked), start; use after code changes |
| `app_status` | Running? Page, shortcut scope, window state, theme, busy flag (also the version, #172), and `focus`: where keys and typed text go (`TextBox#PART_TextBox in Grid#PART_LayoutRoot`, #161) |
| `screenshot(target)` | PNG of `window` or `notation`, taken **after rendering is idle** (`RenderTargetBitmap`) |
| `get_state` | Status, editor (incl. library item id, dirty state) or library (items, selection), notation layout (measures; every notehead with instrument, offset and bounds; annotations such as "o", "+", R/L) |
| `list_commands` / `run_command(id)` | Commands from the `CommandRegistry`, e.g. `navigate.3`, `editor.zoomIn` |
| `send_key(gesture)` / `send_text(text)` | Key gestures (`Ctrl+D3`, `F1`, `Escape`; key-down and key-up, as a real press, #115) and typed text through the normal input handling |
| `load_song(json or sample)` / `get_song` | Load Core song JSON (or the samples `rockGrooveWithFill`, `allSymbols`) into the editor; read it back |
| `wait_until_idle(timeoutMs)` | Wait until layout, notation renders, library and mapping-profile (database) work and audio driver requests are done (no fixed sleeps) |
| `get_log(clear?, max?)` | Recent problems: Avalonia warnings/errors (binding errors, which Avalonia otherwise swallows); harmless "Value is null" warnings of binding paths are left out, unhandled UI and task exceptions (#109) |
| `get_audio_state` | Output, engine (rate, buffer, latency, callbacks, drift), play state (count-in, loop, tempo factor, heard position), transport, mixer channels (volume, mute, solo; render time and audio-thread allocations, #206), drum underruns, errors (#109); `performance` since the last play started (#206): blocks, budget, average and maximum render time, overruns, late callbacks, audio-thread allocations, and the process's GC collections, GC pause time, allocated MB and settings reads (with the silent dev output the late callbacks are not meaningful: it pulls in bursts); `performance.allocations` (#225): what the process allocated **since the previous `get_audio_state`**, sampled by type from the runtime's allocation events (about one per 100 KB, so small types are estimates), and the UI thread's share; two calls a minute apart show what that part of a song costs (the sampling itself adds ≈ 0.7 MB/s, `MoreEventInfo` and `EventWrittenEventArgs`); in the same window (#226) `playFramesPerSecond` (the play view's frames: the display's rate while it plays), `collections` per generation (count, average and longest pause, what survived and which roots kept it: `Stack`, `Older` = old objects that were given young ones, `NewFinalizeQueue` = objects with finalizers, …) and `latestCollections` (the last 30 in full); `performance.glitches` (#226): every block since the play started that came late or overran, with where the song was, the gap, the render time and the collections just before it, grouped by 15 s of the song (`bySongPart`) and the last 40 in full; each glitch says whether it was `audible` (#227: the output had sound in it or the block before; a gap in silence is not heard). Debug builds box `Enum.HasFlag` (`Articulation` in the list); Release builds do not |
| `get_controls(filter?)` | Visible interactive controls of all windows (overlay popups, open flyouts and the play window included): type, name, label, text, value, enabled, tooltip (#109). Auto-complete boxes and their open suggestion list too (#161: the tag box `TagBox`, its suggestions as `Rock 1`); `set_value` types into one, `pointer_click` clicks a suggestion. Screenshots do not show such popups |
| `click(target, index?)` | Click a control found by name, label, text or tooltip: buttons (focus, click handlers + command, as a real click), toggles, list entries (#109); a menu item with a submenu opens it, and `get_controls` lists open submenus (#76) |
| `pointer_click(target, index?, hoverMs?)` | A **real** mouse click (#191): the cursor moves onto the control, rests `hoverMs` (default 800, so a tooltip opens), then the left button goes down and up through Windows input (`SendInput`). Unlike `click`, it passes hit testing, focus, tooltips and the shortcut handling, so it finds bugs `click` cannot. Moves the real mouse and brings Drumpilot to the front. Returns a trace: the press at the window (tunnel), at the control, the release and a button's `Click`, each with its source and handled flag. Maximise the window (or move it to the screen's bottom edge) to test tooltips that must not cover the control |
| `set_value(target, value, index?)` | Combo box item by text, slider number, text box text (committed), toggle true/false (#109) |
| `set_theme(theme)` | `light`, `dark` or `system` (#109) |
| `send_midi(number, value?, kind?)` | A MIDI message as if the kit sent it, stamped now, through the app's `MidiService` (no port or hardware needed): `note` (default), `aftertouch` (choke) or `cc` (CC 4 = hi-hat pedal) (#91) |
| `simulate_hits(pattern?, bars?, offsets?)` | While the play view plays: sends every following note as a kit hit, stamped from the audio clock so it is judged at exactly its time plus the pattern offset. The pattern cycles over the notes: ms offsets (negative = early) with an optional velocity after `@` (default 100, for dynamics #49) and extra hits on the same pad after `&` (`0&-35`: a flam's grace note, `0&100&200`: buzz strokes, #50), `miss`, `wrong` (another pad), e.g. `0,-45,50@120,miss,wrong`. `bars` limits it to played bars (`2-3`); `offsets` fixes the offset per instrument, e.g. `snare=+12,kick=-5` ("play bar 1 with +12 ms on every snare") (#91, #29). In a loop it plays round after round (seamless or with a count-in before every round), at the tempo of the moment; the pattern then counts on over the rounds, so a pattern as long as one round sets each note of it (e.g. `miss` last: every round misses its last note) and one as long as three rounds can vary the rounds (#130) |
| `midi_replay(file, speed?)` | Replays a recorded capture (`testdata/public/midi-captures/*.csv`) into the app with its original spacing, starting now (#91) |
| `get_judgements()` | Live feedback of the play view: counters, accuracy, mean offset, streak, every judged note (bar, offset, instrument, rating, ms), wrong hits, every hit as played with its velocity (`strokes`) and the strength bars shown (`strengthBars`: left, y, length, colour; #162) and the run summary if shown (#91) |
| `import_open(path)` | Opens a Guitar Pro, MusicXML, MIDI or PDF file in the import review without the file picker (path absolute or relative to the repository). Returns the review: tracks with the proposed drum track, metadata, start bar (+ hint), grid (MIDI), sections, sounds without a voice with their current voice and its origin (`default`, `remembered`), `canAdd`, notes per voice of the song as it would be stored, and the voice labels (#38) |
| `import_review(track?, title?, artist?, type?, tags?, startBar?, grid?, assign?, section?)` | Changes the review like the player would and returns its state; no arguments = just the state. `assign` = `sound=voice; …` (sound by name or MIDI key, voice by its label or `ignore`), e.g. `Open Hi Conga=Tom 1; 58=ignore`; `section` previews a section (empty = from the start) (#38) |
| `import_finish(action)` | `add` (returns the library item id), `update` (a changed watch-folder file replaces its item, #121), `practise` (play view, not saved) or `discard`; adding with undecided sounds fails with their names (#38) |
| `book_import(path)` | Imports a course book (#143, `.dpbook`) as **Import book…** would: opens the Courses page and starts the import, which asks in the app's dialog (answer with `click('Add book')` / `click('Update')`) or says why the file is refused. Returns at once |
| `backing_attach(path, itemId?)` | Attaches an audio file as an item's backing track without the file picker (#163); returns the stored track and its alignment offset. `get_state` lists every library item's backing track (name, offset, speed, pinned bars) |
| `watch_folders(folders?, action?)` | Watch folders (#121): sets the folders (`;`-separated, relative to the repository or absolute, empty = none), runs `scan` or `addAllReady`, and returns every watched file (state `ToReview` / `Imported` / `Dismissed` / `Error`, changed flag, linked item, error). Review a file with `import_open(path)`; a changed file opens in update mode |

A full `dotnet build Drumpilot.slnx` fails with file locks while the tool-started app is running; call `app_stop` first.

Errors are returned with their reason (e.g. "Unknown command 'x'. Use list_commands.").

### Covered by the general tools (#163)
- **Mixer**: open it with `run_command('play.mixer')` (play view) or the editor's Mixer button, then `set_value('Volume Drums', '50')`,
  `click('Mute Drums')`, `click('Solo Drums')`; `get_audio_state` reads the channels back.
- **Repeats and endings** (editor, #160): `click('|:')` starts a repeat at the cursor's bar, `set_value('REPEAT', '×2')` ends one there,
  `click('2.')` makes the bar the 2nd ending; `get_song` shows them.
- **Tags** (#161): `set_value('Add tag…', 'Rock')` and `send_key('Enter')`, `pointer_click('Rock 1')` for a suggestion,
  `click('Remove tag')`.
- **Strength bars** (#162): `get_judgements` returns `strokes` and `strengthBars`.

## Planned extensions
- Controls whose label is ambiguous (e.g. the same M/S button in every mixer strip) get an `AutomationProperties.Name`
  ("Solo Drums"); `click` / `set_value` find them by it (and screen readers read it).
- Simulated MIDI hits, recorded-capture replay, a fake clock and judgement readout (#91, M3).
- Every new view registers its commands in the `CommandRegistry`, so `run_command` covers it automatically.
