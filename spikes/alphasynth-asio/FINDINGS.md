# Spike #7: alphaSynth audio routed into our ASIO mixer

**Result: works.** alphaTab's SoundFont synthesizer renders into our own ASIO stream, next to our sample-accurate click, with
both on the same (audio) clock. RustySynth as a fallback is not needed.

Date: 2026-10-29 · alphaTab 1.8.4 · NAudio.Asio 3.3.0 · ASIO4ALL v2, 44.1 kHz, 128 frames · Sonivox SoundFont (Apache-2.0)

## Setup
The SoundFont is not committed. Download it into `soundfont/` before building:
```powershell
$b = "https://raw.githubusercontent.com/CoderLine/alphaTab/main/packages/alphatab/font/sonivox"
Invoke-WebRequest "$b/sonivox.sf2" -OutFile soundfont\sonivox.sf2
dotnet run -- --driver "ASIO4ALL v2" --buffer 128 --seconds 12   # add --audible to hear it
```

## Design (also the proposed production design)
- `AsioSynthOutput` implements alphaTab's `ISynthOutput` with a 2 s stereo ring buffer.
- A **feeder thread** triggers `SampleRequest` whenever the ring is less than half full; the synth answers with `AddSamples`.
  alphaSynth only renders up to its own look-ahead, so the feeder backs off (1 ms) when a request adds nothing.
- The **ASIO callback only copies** from the ring buffer and counts played frames. No synthesis happens on the audio thread.
- `SamplesPlayed` is triggered from the **feeder thread** (not the ASIO thread), so the synth is only ever used from one thread.
- Sample 0 of the stream = tick 0 of the score: the synth is pre-buffered before `device.Start()`.
- alphaTab has no public `EventEmitter` class; the spike implements `IEventEmitter` / `IEventEmitterOfT<T>` (a few lines).
- Score → MIDI: `new MidiFileGenerator(score, settings, new AlphaSynthMidiFileHandler(midi, true)).Generate()`, then `synth.LoadMidiFile(midi)`.

## Results
| Measure | Value |
|---|---|
| SoundFont load (1.3 MB) | 26 ms |
| MIDI generation + load (4 bars) | ≈ 60 ms (incl. JIT) |
| Render cost per synth chunk | mean 0.25 ms, max 1.5 ms |
| ASIO underruns (12 s, 128 frames) | **0** |
| Synth `TimePosition` vs audio clock | within 0 … −3 ms (updated per rendered chunk) |
| Synth note onsets vs click grid (offline onset detection, 29 onsets) | mean **−0.35 ms**, SD **1.47 ms**, max 6.9 ms (detection resolution 0.7 ms; the max is probably a soft hi-hat attack) |

## Conclusions
- alphaSynth is suitable for reference drum playback (#21) and full-arrangement playback (#62) through our own mixer.
- Synth timing granularity is ≈ 1.5 ms. That is fine for reference playback; **judging never uses synth timing**, only the score's
  tick positions mapped through the tempo map onto the audio clock.
- alphaSynth also has its own metronome and count-in (`MetronomeVolume`, `CountInVolume`). We keep **our own** sample-accurate
  metronome (#20) for full control (spoken count-in, gap click, custom samples).
