# Spike #6: MIDI input timestamps and jitter (Alesis Crimson II)

**Result: both Windows MIDI APIs are precise enough; Drumpilot timestamps hits itself (QPC on arrival).**

Date: 2026-10-29 · NAudio.WinMM 3.3.0 / WinRT `Windows.Devices.Midi` · Windows 11 · Crimson II via USB-MIDI

## Setup on the owner's PC
- The Crimson II appears as **"Alesis Crimson II"** (direct USB-MIDI port). Two **virtual ports** ("Alesis 1", "Alesis 2",
  teVirtualMIDI driver) are used by a splitter so that Beatlii and Superior Drummer can run in parallel.
- **The direct port is exclusive** (owner, 2026-10-29): whoever opens it first gets it. During the capture the spike held the
  direct port, so the splitter could not forward anything; the virtual ports only carried reset messages (CC 121 / CC 123).
- **Consequence:** when the splitter is used, Drumpilot must read a **virtual port** and must not grab the direct port.
  The owner added a third virtual port **"Alesis 3"** for Drumpilot; it is the hard-coded default until the device settings (#24) exist.
- **Verified via the splitter** (30 s capture on "Alesis 3"): all message types arrive (notes, poly aftertouch chokes, CC 4, MIDI clock),
  and the arrival jitter is unchanged (SD 0.39 ms vs. 0.42 ms on the direct port). The splitter adds no measurable jitter; its constant
  delay is still unknown and will be measured against a click in M3 (#24).
  The splitter's additional latency is not measured yet (it cannot be captured on both ports at the same time).
- Windows MIDI Services (multi-client MIDI 2.0 stack, `midisrv`) is **not installed** on this PC.

## Tool
```powershell
dotnet run -- --list
dotnet run -- --api winmm --seconds 90              # default port: "Alesis 3" (virtual port reserved for Drumpilot)
dotnet run -- --api winrt --seconds 90
dotnet run -- --api winmm --port "Alesis Crimson II" # direct port: only when the splitter is NOT running
```
Reports: [crimson2-dump.md](crimson2-dump.md). Raw streams (test data): [`testdata/public/midi-captures/`](../../testdata/public/midi-captures/).

## Results
| | WinMM (NAudio.WinMM) | WinRT (Windows.Devices.Midi) |
|---|---|---|
| Messages in 90 s | 3870 | 4380 |
| API timestamp resolution | whole milliseconds | whole milliseconds |
| Arrival (QPC) − API timestamp | SD **0.42 ms**, range −0.87 … +2.21 ms | SD **0.30 ms**, range −0.54 … +0.72 ms |
| Notes of one chord | 1.2 ms apart on average (max 2.2 ms) | 1.4 ms apart on average (max 2.5 ms) |

### What the module sends (owner's custom note map, MIDI channel 10)
| Message | Numbers | Remarks |
|---|---|---|
| Note on | 8, 22, 23, 36, 38, 40, 43, 47, 50, 51, 52, 53, 58, 60, 75, 80, 82 | Pad assignment is done by the learn wizard (#26); GM would suggest 36 kick, 38 snare, 40 snare rim, 43/47/50/58 toms, 51/53 ride bow/bell |
| Note on, velocity 0 | same notes | used as note-off |
| Poly aftertouch | 8, 23 | **cymbal chokes** (grab the cymbal) |
| CC 4 | 0–127 | **hi-hat pedal** position (continuous) |
| MIDI clock `F8` | 24 per beat | the module broadcasts its own tempo (ignored for now; could be used for syncing later) |

## Conclusions
- **Timestamp source: our own QPC timestamp, taken in the MIDI callback.** Both APIs deliver whole-millisecond timestamps,
  and arrival jitter relative to them is only 0.3–0.4 ms. QPC is mapped onto the audio clock as specified in ADR-0005.
- **API choice: WinMM via NAudio.WinMM** for M3. It is simpler (no Windows SDK target framework) and the difference to WinRT
  (0.30 vs 0.42 ms SD) is irrelevant compared with ±10–60 ms timing windows. The input layer stays behind an interface, so
  WinRT or Windows MIDI Services can be added later.
- **Chord grouping:** notes of one chord arrive up to ~2.5 ms apart. The judging engine must not treat them as separate early/late events.
- **Mapping profile needs:** note on/off (velocity 0), poly aftertouch → choke, CC 4 → hi-hat openness, and ignoring the clock and reset messages.
- **Device selection (#24):** show the direct device and virtual ports. With the owner's splitter setup, use a virtual port; warn when
  opening the direct port that other apps (Beatlii, Superior Drummer) will no longer receive MIDI. Superior Drummer stays the
  sound source, so Drumpilot does not need to play hit sounds (#75 stays lowest priority).

## First look at the owner's playing (not a measurement with a click)
A steady run of 26 snare hits ~158 ms apart had an interval SD of ≈ 13 ms (8 %), i.e. roughly ±9 ms per hit around a steady
tempo. Odd and even intervals alternate (≈ 153 vs ≈ 163 ms), which could be a hand imbalance with alternating sticking.
This suggests a future "hand balance" statistic.
