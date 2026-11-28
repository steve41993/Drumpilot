# ADR-0005: Audio sample clock as master clock

- **Status:** Accepted (2026-10-29, spikes #5, #6 and #7)

## Context
Timing judgements must be accurate to a few milliseconds. Sources of error: MIDI transport/driver jitter, ASIO buffer
latency, UI frame timing, and drift between the system clock and the audio clock.

## Decision
- The ASIO output sample position is the master clock for song time.
- Each ASIO buffer callback records `(QPC timestamp, sample position)`. The QPC → sample mapping is a **continuously fitted
  linear model** over a sliding window of recent callbacks. It is drift-corrected and never computed from the nominal sample rate.
- MIDI hits are stamped with **QPC in the MIDI callback** (not with the API timestamp) and converted to song time through this mapping.
- Input and output latency compensation follow #28: hardware-reported latency by default, optional tap test, manual fine-tune.
- The UI never measures time itself; it only displays snapshots.

## Evidence
| Measurement | Result | Spike |
|---|---|---|
| ASIO callback regularity | SD 0.01–0.02 ms (ASIO4ALL, 64–512 frames), 0.41 ms (Realtek); UMC callbacks come in USB-frame bursts | #5 |
| Audio clock vs QPC drift | ASIO4ALL/Realtek ≈ 0.1–1 ppm; **Behringer UMC 143 ppm** (≈ 34 ms over 4 minutes) | #5 |
| QPC → sample mapping error (fitted) | residual SD 0.01–0.27 ms, max < 2 ms | #5 |
| Click scheduling by sample index | 0 samples deviation | #5 |
| alphaSynth vs click grid | mean −0.35 ms, SD 1.47 ms | #7 |
| MIDI API timestamps | whole ms only (WinMM and WinRT) | #6 |
| MIDI arrival jitter vs API timestamp | SD 0.30 ms (WinRT), 0.42 ms (WinMM) | #6 |
| Chord notes from the module | arrive up to ≈ 2.5 ms apart | #6 |

## Consequences
- Playback, metronome, synth and judging cannot drift apart. The UMC case shows that a nominal-rate assumption would cost ~34 ms per song.
- Total measurement uncertainty (MIDI ≈ 0.4 ms + mapping ≈ 0.3 ms) is far below the smallest timing window (±15 ms Pro, #113).
- The judging engine groups chord notes arriving within a few ms.
