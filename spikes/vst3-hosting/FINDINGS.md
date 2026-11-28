# Spike #188: host a VST3 instrument

**Question:** what does hosting a drum VST3 inside Drumpilot (#110) cost, and should we do it?

**Answer:** it is feasible and cheap at run time. Recommended for #110, in-process first, behind a setting, with the plug-in's
editor in its own window. Out-of-process is a later hardening step, not a requirement.

## Setup

- `native/`: `vsthost.dll`, ≈ 300 lines of C++ on the VST 3 SDK's hosting classes (`Module`, `PlugProvider`, `HostProcessData`,
  `EventList`; SDK 3.8.1, MIT since 3.8, allowed by ADR-0006). C API: `vh_load`, `vh_note`, `vh_process`, `vh_editor_open/close`,
  `vh_buses`, `vh_unload`. Built with CMake + MSVC (VS 2022 Build Tools); VSTGUI not needed. No JUCE.
- `VstSpike/`: .NET harness (P/Invoke). Runs the plug-in standalone, as an `IMixerSource` inside Drumpilot's `AudioEngine`, in a
  child process, and with its editor in a child window.
- Plug-in: **Superior Drummer 3** 3.4.3 (Core library, default kit), 48 kHz, 128-frame blocks (2.67 ms). No light free VST3 drum
  plug-in was installed, so only the heavy case is measured.
- Not in a real ASIO callback: blocks were rendered as fast as possible on a normal thread. The numbers are CPU cost per block, not
  device behaviour. The real-time thread will only make them steadier.

## Results (`results-sd3.txt`)

| What | Superior Drummer 3 |
|---|---|
| Load (module + component + controller + activate) | 1.4–3.8 s (first run cold) |
| Private memory of the host process | +190 MB after load, +226 MB once the kit sounds (SD3 itself reports ≈ 1 GB in its UI: streamed/mapped sample cache) |
| First sound | ≈ 0.1–2 s after load, **only if the UI thread pumps Windows messages** (see below); the first bar is partly silent while samples stream in |
| CPU per 128-frame block (60 s groove: kick, snare, hi-hat 8ths) | mean 0.09 ms, p99 0.14 ms, p99.9 0.19 ms, max 0.27 ms: **3 % of the budget** |
| Inside `AudioEngine.Read` (mixer, one channel) | mean 0.09 ms, p99.9 0.47 ms; 1 of 2000 blocks over budget (3.1 ms, a GC/scheduling outlier of the test thread) |
| Out-of-process round trip per block (shared memory + two events) | mean 0.14 ms, median 0.14, p99 0.22, p99.9 0.40, one 31 ms outlier in 22 500 blocks |
| … of which in the plug-in | mean 0.10 ms: the hop itself costs ≈ 0.04 ms |
| Editor | 1190 × 805 px, opened in 0.3 s in a child HWND (checked on a capture, not kept: third-party UI); draws and works while audio runs |
| Output buses | 16 stereo buses (S1/2 … S31/32); S1/2 is the main mix, the others are switched off |

## Findings

1. **The SDK hosting classes are enough.** Load, bus setup (main stereo out + first event input on, the rest off), `setupProcessing`,
   `setActive`, `process` with note events: about 300 lines. Events carry a sample offset, so hits can be placed inside the block
   exactly as `KitSampler` does (clock frame + one buffer); latency is the same as for the built-in kit.
2. **The UI thread must pump messages.** SD3 loaded but stayed silent until the creating thread ran a message loop: its loader
   finishes on the UI thread. In Drumpilot the plug-in has to be created on Avalonia's UI thread (which pumps anyway); a
   background thread without a loop would leave it silent.
3. **Run-time cost is negligible**; the cost is memory and load time. SD3 at ≈ 0.1 ms per block leaves the engine plenty of room.
   Loading takes seconds and hundreds of MB, so it belongs in the background with a "loading…" state, like the sample kit.
4. **Editor embedding works** with a child HWND, which is what Avalonia's `NativeControlHost` creates. Not covered: DPI scaling
   (`IPlugViewContentScaleSupport`), keyboard focus between Avalonia and the plug-in window, resizing. A separate top-level window
   (as most DAWs do) avoids the focus issues and is the simpler first step.
5. **Out-of-process is affordable** (≈ 0.04 ms per hop) and isolates crashes: a killed server is noticed on the next block and the
   host plays silence. But a synchronous hop inside the audio callback depends on two processes being scheduled in time (one 31 ms
   stall in 22 500 blocks here, on a normal-priority thread); doing it safely needs MMCSS priority in both processes or one block of
   extra buffering. It also doubles the editor work (the editor lives in the other process). Worth it only if crashing plug-ins turn
   out to be a real problem.
6. **Packaging:** `vsthost.dll` is a native x64 build step (CMake + MSVC) the project does not have yet; it can be built in CI or
   checked in as a binary with its source. Windows only, like ASIO. VST3 plug-ins are found in `%CommonProgramFiles%\VST3`.

## Recommendation for #110

Do it, in this order:

1. `Drumpilot.Vst` (native `vsthost.dll` + a P/Invoke wrapper) and a `VstInstrument : IMixerSource` that takes the kit's hits and
   the song's drums (`DrumMidi.Hits`) as note events with sample offsets. In-process, created on the UI thread.
2. Settings → Audio → Sound libraries → Drum sounds: a third source next to the built-in kit / own SFZ kit / SoundFont: "VST3
   instrument…" listing `%CommonProgramFiles%\VST3`; the plug-in's state (its chosen kit) saved with `IComponent::getState`.
3. "Open plug-in window": the editor in its own top-level window first; embedding via `NativeControlHost` later if wanted.
4. Out-of-process only if users report plug-in crashes.

Effort: about 3–5 days for 1–3, most of it in packaging the native DLL, state saving and the settings UI.

## Reproduce

```
cmake -S native -B <build> -G Ninja -DCMAKE_BUILD_TYPE=Release -DVST3_SDK=<vst3sdk 3.8.1 with its cmake submodule>
cmake --build <build> --target vsthost
dotnet build VstSpike -c Release   # then copy vsthost.dll next to VstSpike.exe
VstSpike inproc  "C:\Program Files\Common Files\VST3\Superior Drummer 3.vst3" groove.wav
VstSpike outproc "C:\Program Files\Common Files\VST3\Superior Drummer 3.vst3"
VstSpike editor  "C:\Program Files\Common Files\VST3\Superior Drummer 3.vst3" editor.png
```
