# Spike #5: ASIO output and sample-accurate metronome

Date: 2026-10-29 · NAudio.Asio **3.3.0** (`AsioDevice` API) · .NET 10 · Windows 11

## How to run
```powershell
dotnet run -- --list                                  # list ASIO drivers
dotnet run -- --seconds 10                            # all drivers, silent, preferred buffer
dotnet run -- --driver "UMC ASIO Driver" --buffer 128 --seconds 10
dotnet run -- --driver "ASIO4ALL v2" --audible        # actually play the click
```
Without `--audible` the device plays silence; timing is measured identically.

## Method
- `MetronomeProvider` (an `ISampleProvider`) generates clicks at exact sample indices (`beat × sampleRate × 60 / bpm`), with an accent on beat 1.
- Every `Read` call (one per ASIO buffer switch) records a `Stopwatch` (QPC) timestamp and the sample position.
- Statistics: callback interval mean/SD/p99/max; linear fit sample position → QPC gives the **drift** between the audio
  clock and QPC and the **mapping residual**, i.e. how accurately a QPC timestamp, such as a MIDI hit, can be mapped onto the audio clock.
- The first 4 s of the generated stream are written to a WAV and re-analysed for click onsets.

## Results (this PC)
| Driver | Rate | Buffer | Reported latency in/out | Callback SD | p99 / max | Drift | Mapping residual SD / max |
|---|---|---|---|---|---|---|---|
| ASIO4ALL v2 | 44.1 kHz | 512 (11.6 ms, preferred) | 13.6 / 13.6 ms | 0.017 ms | 11.65 / 11.82 ms | −0.1 ppm | 0.012 / 0.203 ms |
| ASIO4ALL v2 | 44.1 kHz | 128 (2.9 ms) | 4.9 / 4.9 ms | 0.022 ms | 2.93 / 3.38 ms | 0.2 ppm | 0.015 / 0.486 ms |
| ASIO4ALL v2 | 44.1 kHz | 64 (1.45 ms) | 3.4 / 3.4 ms | 0.011 ms | 1.47 / 1.54 ms | 0.1 ppm | 0.007 / 0.097 ms |
| Realtek ASIO | 48 kHz | 384 (8 ms, fixed) | 8.0 / 16.0 ms | 0.413 ms | 8.59 / 8.67 ms | 1.1 ppm | 0.240 / 0.457 ms |
| UMC ASIO Driver (Behringer) | 192 kHz | 128 (0.67 ms, preferred) | 2.2 / 3.5 ms | 0.435 ms ¹ | 1.10 / 1.19 ms | **143 ppm** | 0.274 / 0.587 ms |
| UMC ASIO Driver | 192 kHz | 64 (0.33 ms) | 1.8 / 3.5 ms | 0.428 ms ¹ | 1.03 / 2.36 ms | 144 ppm | 0.270 / 1.918 ms |
| UMC ASIO Driver | 192 kHz | 32 (0.17 ms) | 1.7 / 3.5 ms | 0.328 ms ¹ | 0.95 / 2.19 ms | 143 ppm | 0.261 / 1.713 ms |

¹ The UMC runs at 192 kHz (driver setting). At sub-millisecond buffers the callbacks arrive in bursts that follow the 1 ms
USB frame rhythm (min interval 0.008–0.04 ms), so the interval SD and the "late" count are not meaningful there. The audio
stream itself is fine; the reported output latency is 3.5 ms.

No callback arrived later than 1.5× its buffer period with ASIO4ALL or Realtek. Click onsets in the generated stream deviate by **0 samples** from the ideal beat positions.

## Conclusions
- NAudio 3.3 `AsioDevice` works for output: open by name, `InitPlayback(new AsioPlaybackOptions { Source, OutputChannels, BufferSize })`, `Start()`.
- ASIO drivers are COM objects: **create and use them on an STA thread.**
- NAudio 3 uses `ISampleProvider.Read(Span<float>)`.
- **Master clock confirmed** ([ADR-0005](../../docs/decisions/ADR-0005-audio-master-clock.md)): the audio clock and QPC agree to ~1 ppm (≈ 0.004 ms drift over a 4-minute song). A QPC timestamp maps onto the sample clock with < 0.5 ms error. Scheduling by sample index is exact.
- The output latency reported by the driver (e.g. 4.9 ms at 128 frames) is the value for hardware-based latency compensation (#28).
- **The UMC clock runs 143 ppm off QPC** (≈ 34 ms over 4 minutes). So the QPC → sample mapping must be **fitted continuously
  (drift-corrected)**, never computed from the nominal sample rate. Measured mapping error with the fit: SD 0.27 ms.
- Recommended setting for the UMC: 48 kHz and 128 frames (≈ 2.7 ms buffer). 192 kHz brings no benefit for a click and
  synth and costs CPU. ASIO4ALL at 128 frames is a good fallback (4.9 ms output latency).
