# ADR-0009: Audio → notation with a bundled Beat This! and an optional user-supplied ADTOF

- **Status:** Accepted (2026-11-15, spike #67, owner decision). The import built on it (#184) is **on hold** (2026-11-15, owner):
  in the app the songs it made were wrong for most parts. The work is kept on branch `archive/184-import-from-audio`.

## Context
A new song can start from a recording alone (#67, owner): the tab is made from it rather than aligned to it. That needs two
things, under [ADR-0006](ADR-0006-license-policy.md):
- **A grid:** where bar 1 is, the beats and the tempo, including the drift of a recording that was not played to a fixed click
  (the owner's Fit For An Autopsy songs).
- **The notes:** which drum is hit when.

Spike #67 ([findings](../../spikes/audio-transcription/FINDINGS.md)) compared the open models on the owner's songs, against their
tabs aligned to the recordings (#180):
- **Beat This!** (JKU Linz, ISMIR 2024) is MIT for code and weights.
  - Bar 1 within ±65 ms on every song.
  - Downbeats F 0.62–0.88 (Puppe 0.88).
  - It follows the tempo drift, and its typical error is half the tempo in half-time feels.
- **ADTOF** (Zehren et al.) is the best-trained drum transcriber (359 h of real music), but CC BY-NC-SA.
  - Kick and snare F 0.93–0.99, toms 0.67–0.92, hi-hat and cymbals 0.27–0.79.
  - Hi-hat and cymbals partly differ from the tabs only by notation choice.
- Omnizart and Magenta OaF Drums don't state a licence for their weights and need Python to convert. ADTLib was last updated in
  2018.
- A model-free fallback (onsets per frequency band) gets the kick (0.73–0.82) but not the snare (0.40) or the hi-hat.

Speed on the owner's PC (i7-4810MQ, 2014), for a 4.5-minute song: Beat This! about 25 s, ADTOF about 4 s, both on the CPU.

## Decision
- **Runtime:** ONNX Runtime on the CPU, as for drum removal ([ADR-0008](ADR-0008-drum-removal.md)).
- **Bundled: Beat This!**
  - The ONNX export of the `final0` checkpoint (190 MB fp32), fetched at build time from a pinned URL with a checked SHA-256, like
    Spleeter.
  - Our code computes its log-mel input and runs it in 30-second windows.
  - It gives the beats and downbeats from which the import makes the bars, the first downbeat and the tempo map.
- **Optional, user-supplied: ADTOF** (`adtof_frame_rnn.onnx`, 2.2 MB, the thebluescreen export with the spectrogram inside the
  graph).
  - The user downloads and selects it in the settings, like the HTDemucs model.
  - The app links to the source, states the non-commercial licence, and never downloads or ships it.
  - It runs on the **full mix**: no drum removal is needed for transcription.
  - Its five classes become kick, snare, toms, hi-hat and crash/ride.
- **Without ADTOF** the import still makes the grid (bars, tempo, the recording as backing track) with empty bars, to be filled
  in the editor or by recording on the kit (#72). The band fallback is not shipped.
- **The player has the last word:** the import's review lets them move the first downbeat, halve or double the tempo, and set the
  time signature before the song is added. Auto-align (#180) pins whatever drift is left.

## Consequences
- The installer grows by 190 MB for Beat This!. Install size is not important yet (owner); a smaller export of the `small0`
  checkpoint (8 MB in PyTorch) can replace it later and would need Python once to convert.
- The notes are only as good as the model: hi-hat vs. cymbal and open vs. closed hi-hat need checking in the review or the editor.
- Toms come as one class; spreading them over the kit's toms needs their pitch (a later refinement).
- The workflow (new song from an audio file: attach, grid, transcribe, review) is described in #67 and becomes the M11 import
  issue(s).
