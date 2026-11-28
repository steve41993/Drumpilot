# ADR-0008: Drum removal with a bundled Spleeter and an optional user-supplied HTDemucs

- **Status:** Accepted (2026-11-09, spike #137, owner decision)

## Context
Backing tracks (#63) are usually original recordings with drums. To play along, the drums must be removed or turned down (#68).
That needs a source-separation model. Spike #137 ([findings](../../spikes/stem-separation/FINDINGS.md)) compared the open models:
- **HTDemucs** (Meta) separates best. Its weights are "provided only for scientific purposes" (author, demucs#327) because they
  were trained on MusDB. That counts as non-commercial, so it can't be bundled under [ADR-0006](ADR-0006-license-policy.md).
- **Spleeter 4stems** (Deezer) is MIT for the code and the pre-trained models (JOSS paper) and was trained on Deezer's own data.
  It separates worse: more of the other instruments goes with the drums in dense mixes, and above 11 kHz there is no real mask.
- **Open-Unmix L** (CC BY-NC-SA) and the **UVR community models** (unclear licences) are not allowed.

Speed on the owner's PC (i7-4810MQ, 4 cores, 2014) for a 4.6-minute song: Spleeter about 40 s, HTDemucs about 3.7 min.
Neither is real-time, and both are fine as a one-off background job.

## Decision
- **Runtime:** ONNX Runtime (`Microsoft.ML.OnnxRuntime`, MIT) on the CPU.
- **Bundled:** Spleeter 4stems as four fp16 ONNX files (≈ 79 MB, the Best-Practice export; graph Apache-2.0, weights MIT). Our
  code does the STFT, the masks and the inverse.
- **Optional, user-supplied:** the **htdemucs_ft drums specialist** as ONNX (`htdemucs_ft_drums_fp16weights.onnx`, 166 MB, StemSplitio
  export). Any HTDemucs ONNX with the same input and output works. The user downloads it and selects it in the settings, like
  their own `.sf2`. The app links to the source and states the research-only licence; it never downloads or ships the file itself.
  When the file is set, it replaces Spleeter. Drumless = the mix less the model's drums, so the other instruments stay as
  recorded. (Owner, round 2: standard HTDemucs, ft and ft-hq sound about the same, and ft is the smallest.)
- **Quality setting** for HTDemucs: *Normal* (25 % overlap, as Demucs) or *High* (50 % overlap, 2 shifts, ≈ 2.7× the time). The owner
  didn't find High worth it, but offered it for songs where it helps (it may be slightly cleaner on crashes).
- **Spleeter is fetched at build time** from a pinned URL with a checked SHA-256 (like a NuGet restore), not committed to git: the
  repository is 12 MB and the models would add 79 MB.
- **Once per backing track:** the separation runs in the background with progress. Only the **drumless** version is stored, next to
  the backing file (`media/backing/<sha256>.nodrums.<model>.*`). Any drum level `g` plays as `g × original + (1 − g) × drumless`,
  because original = drums + drumless.
- **Own drumless file (#169, owner):** a drumless version made elsewhere (UVR with the best community models, MVSEP, DAW stems)
  can be attached instead. It is aligned to the recording (found by cross-correlation, nudged on its own page) and stored like a
  model's result; it ranks above them. This is the way to quality the bundled or user-supplied models cannot reach.
- **Control:** the mixer's backing strip gets the drums in the recording as 0–100 %. It is 100 % (the recording as it is) until the
  drums have been removed; then it starts at 0 % (owner). Raising it to 10–20 % fills the dips mentioned below.

## Consequences
- The installer grows by about 80 MB (models) plus the ONNX Runtime native library.
- Spleeter is only a fallback: the owner rated it 2/5 (drum sounds left, a poor drums track) against 4/5 for HTDemucs.
- "Mix less drums" leaves **volume dips** in the other instruments where drums were removed: whatever of them the model counts as
  drums goes with them. A drum level a little above 0 % fills them; the full ft bag (4× the time) could avoid them later.
- ADR-0006 gets a note: user-supplied models (like user SoundFonts) are not bundled dependencies. The app must not download them or
  hide their licence.
- A better permissively licensed model can replace Spleeter later behind the same interface.
