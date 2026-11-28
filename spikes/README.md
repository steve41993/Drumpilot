# Spikes

Time-boxed technical prototypes for milestone M0. They are **not** part of `Drumpilot.slnx` and are not production code.
Each spike folder has a `FINDINGS.md`; decisions go into the ADRs in `docs/decisions/`.

| Spike | Issue |
|---|---|
| [alphasynth-asio](alphasynth-asio/) | #7 alphaSynth → ASIO mixer ([findings](alphasynth-asio/FINDINGS.md)) |
| [midi-timing](midi-timing/) | #6 MIDI timestamps + module dump ([findings](midi-timing/FINDINGS.md)) |
| [asio-metronome](asio-metronome/) | #5 ASIO output + metronome ([findings](asio-metronome/FINDINGS.md)) |
| [alphatab-avalonia](alphatab-avalonia/) | #4 alphaTab .NET inside Avalonia: **accepted** ([findings](alphatab-avalonia/FINDINGS.md)) |
| [stem-separation](stem-separation/) | #137 drum removal: Spleeter bundled, HTDemucs optional ([findings](stem-separation/FINDINGS.md), ADR-0008) |
| [audio-transcription](audio-transcription/) | #67 audio → drum notation: Beat This! bundled, ADTOF user-supplied ([findings](audio-transcription/FINDINGS.md), ADR-0009) |
| [midi-roundtrip](midi-roundtrip/) | #132 MIDI round trip for the input latency: **no-go** ([findings](midi-roundtrip/FINDINGS.md)) |
| [vst3-hosting](vst3-hosting/) | #188 VST3 instrument hosting: feasible, in-process recommended for #110 ([findings](vst3-hosting/FINDINGS.md)) |
