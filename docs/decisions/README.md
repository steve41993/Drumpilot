# Architecture Decision Records

Each significant decision gets its own ADR: `ADR-NNNN-short-title.md` with **Status** (Proposed / Accepted / Superseded),
**Context**, **Decision** and **Consequences**. Superseding an ADR means writing a new one and linking both ways.

| ADR | Title | Status |
|---|---|---|
| [0001](ADR-0001-avalonia-ui.md) | Avalonia as UI framework | Accepted |
| [0002](ADR-0002-alphatab-notation.md) | alphaTab for notation, import and SoundFont playback | Accepted (spike #4) |
| [0003](ADR-0003-sqlite.md) | Local SQLite storage, single user | Accepted |
| [0004](ADR-0004-timing-presets.md) | Fixed-millisecond timing presets | Accepted (values tuned in M3) |
| [0005](ADR-0005-audio-master-clock.md) | Audio sample clock as master clock | Accepted (spikes #5–#7) |
| [0006](ADR-0006-license-policy.md) | Dependency license policy | Accepted |
| [0007](ADR-0007-alphatab-drum-renderer.md) | Drum engraving through a publicized alphaTab renderer | Accepted (#93) |
| [0008](ADR-0008-drum-removal.md) | Drum removal: bundled Spleeter, optional user-supplied HTDemucs (ONNX Runtime) | Accepted (spike #137) |
| [0009](ADR-0009-audio-transcription.md) | Audio → notation: bundled Beat This!, optional user-supplied ADTOF (ONNX Runtime) | Accepted (spike #67) |
