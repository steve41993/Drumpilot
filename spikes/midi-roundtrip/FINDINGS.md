# Spike #132: MIDI round trip to estimate the MIDI input latency

**Result: no-go.** The owner's module doesn't answer anything a round trip could time. Even if it did, a round trip measures the
wrong part of the delay. The MIDI input latency stays as it is: the per-input value in Settings → Latency, plus the optional
play-along test (#28).

## Setup

- Alesis Crimson II on USB MIDI: the `Alesis Crimson II` input and output ports, WinMM through NAudio 3.3. No splitter had the
  ports open.
- `Program.cs` sends N pings 150 ms apart, waits up to 500 ms for each answer and prints min / median / mean / max / SD.
- `--list` lists the ports. `--mode listen` only shows what arrives (a check that the input works; not run, see below).

## Measurements (2026-11-22)

| Probe | What it needs from the module | Crimson II |
|---|---|---|
| Universal Identity Request `F0 7E 7F 06 01 F7` (20 pings) | firmware answers `F0 7E id 06 02 … F7` | **no answer** (0 / 20) |
| Note On ch. 10, velocity 1 (10 pings) | soft thru / echo of its MIDI input | **no answer** (0 / 10) |
| Active Sensing `FE` (10 pings) | thru | **no answer** (0 / 10) |
| Baseline: loopMIDI port `Alesis 3`, out → in (20 pings) | none (software loopback) | min 0.21, median 0.26, mean 0.41, max 3.51 ms, SD 0.71 ms |

Nothing at all arrived on the Crimson's input during the probes. The same input port delivered every pad hit and the pedal
later the same day (#77, hit monitor), so the module really doesn't answer.

## Why it would not help anyway

- **What a round trip times:** the USB transport and the module firmware answering a message. **What the player feels:** pad
  scanning, trigger detection and the module's processing before the Note On leaves it. That part is on one path only (pad → PC),
  and a message sent *to* the module never goes through it.
- **The PC side is negligible:** the WinMM loopback above takes about a quarter of a millisecond. USB MIDI class transport adds
  about 1 ms at most. Halving a round trip would therefore report ≈ 1 ms, while the real pad-to-message delay of e-drum modules
  is several milliseconds.
- **Coverage:** many modules have no MIDI OUT path that answers (no Identity Reply, no soft thru), as the Crimson II shows. Inputs
  that are in-only can't be measured at all.

## Recommendation

- Don't build a "Measure latency" button on a MIDI round trip.
- Keep the play-along test (#28): it measures the whole chain the player hears and feels.
- A module-specific known value (e.g. from the manufacturer) can still be typed in per input.
