# Idea hub

A collection of inspiration and future ideas. Concrete ideas become Gitea issues (usually in the **Backlog** milestone,
`state/plan`) and are linked here.

## smart-beat — main inspiration
https://github.com/mbalyi/smart-beat. A tab/score editor and player (Tauri + React + **alphaTab**).

> **License note:** smart-beat's source is under the *PolyForm Noncommercial License 1.0.0*. We use it **only as a source of
> ideas. No code, assets or models are copied.** Its optional AI model (MuScriptor) has CC BY-NC 4.0 weights, which our
> [license policy](decisions/ADR-0006-license-policy.md) does not allow.

Ideas worth taking:
| Idea | smart-beat | Drumpilot status |
|---|---|---|
| alphaTab for GP/MusicXML/MIDI import, rendering, cursor and SoundFont playback | core of their app | M0 spike (supports our choice) |
| Choice of SoundFonts (FluidR3, GeneralUser GS, MuseScore General …), custom .sf2/.sf3 | yes | M9 |
| Per-track mixer (volume, pan, mute, solo), saved per song | yes | M9 |
| Speed 25–200 %, speed trainer from slow up to the target tempo | yes | M5 (tempo trainer) |
| Loop bars, metronome, count-in | yes | M5 / M2 |
| Drum pad view following playback | yes | Backlog idea: "kit view" showing which pad comes next |
| Record to tab (drums: kick/snare/hi-hat detection from audio) | beta | Backlog: audio → drum notation |
| Audio to tab with an AI model | beta | Backlog: audio → drum notation |
| Stem separation (mute/solo instruments of a recording) | coming soon | Backlog: stem separation |
| Audio tracks aligned with the score | coming soon | M9 backing tracks |
| Practice together (shared metronome/loop online) | coming soon | Not planned (maybe later) |
| Export MusicXML / MIDI / GP / WAV | yes | Backlog: export |
| Lists what each file format cannot hold | yes | Document in M4 import |

## Beatlii — reference app
Installed locally (Flutter, libmpv, SQLite). Reference for the play-view look (counter bar, section box, page with moving
cursor) and the song-library experience. Not a clone: Drumpilot focuses on technique courses, deeper judging and statistics.

## Future ideas (backlog)
- **Audio → drum notation**: import an mp3, separate the drum stem (e.g. Demucs, MIT), transcribe kick/snare/hi-hat/toms/cymbals
  with an ONNX model run from .NET. Model weight licenses must be checked (no NC weights).
- **Stem separation** for backing tracks: mute the original drums and play along with the rest of the band.
- **MCP server**: Drumpilot exposes its library, statistics and sessions as MCP tools, so an AI assistant can analyse progress
  and create exercises.
- **AI practice coach** on top of the MCP server: "my snare rushes at fast tempos, build me a 10-minute routine".
- **Dev-tooling MCP**: moved into M1 (#71); simulated MIDI and clock in M3 (#91). One MCP server with dev and product tool sets.
- **Kit as remote control**: start/stop/restart/tempo via dedicated pads or pedal combinations.
- **PDF/OMR import** of drum sheet music.
- **Record from kit into the editor** with quantization.
- **Kit view**: animated pad layout highlighting the next hits (useful for beginners).
- **Hit pass-through**: the app produces drum sounds from your hits (lowest priority).
- More mapping presets (Roland TD, EFNOTE, 2box, Yamaha …).
- German localization; multiple profiles; cloud sync.
