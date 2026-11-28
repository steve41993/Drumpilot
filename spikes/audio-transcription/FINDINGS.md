# Spike #67: audio → drum notation (a new song from a recording)

**Question:** can Drumpilot make drum notation from a recording alone, under the licence policy
([ADR-0006](../../docs/decisions/ADR-0006-license-policy.md))? How does it find bar 1 and the tempo, how accurate are the notes per
instrument, and how fast is it on the owner's PC?

**Answer:** yes.
- **Beat This!** (MIT, bundled) finds the beats and the bar starts. Bar 1 lands within ±65 ms on every song tested.
- **ADTOF** (non-commercial, user-supplied like HTDemucs) transcribes the drums: kick and snare at F 0.93–0.99 against the
  owner's tabs, toms 0.67–0.92, cymbals and hi-hat weaker.
- Both run through ONNX Runtime in .NET: about 30 s per song in total.

See [ADR-0009](../../docs/decisions/ADR-0009-audio-transcription.md).

## Licences
| Candidate | Purpose | Code | Weights | Verdict |
|---|---|---|---|---|
| [Beat This!](https://github.com/CPJKU/beat_this) (JKU Linz, ISMIR 2024) | beats + downbeats | MIT | MIT: "The code and the published model weights are released under the MIT license." | **Can be bundled** |
| ONNX export [musetric/beat-this-onnx](https://huggingface.co/musetric/beat-this-onnx) | the same, `final0` | MIT | MIT (inherited) | can be bundled; 190 MB fp32 |
| [ADTOF](https://github.com/MZehren/ADTOF) Frame_RNN (Zehren et al.) | drum transcription, 5 classes | CC BY-NC-SA 4.0 | CC BY-NC-SA 4.0 | **Must not be bundled**; user-supplied (owner decision 2026-11-15) |
| ONNX export [thebluescreen/adtof-drums-onnx](https://huggingface.co/thebluescreen/adtof-drums-onnx) | the same, spectrogram inside the graph | — | CC BY-NC-SA 4.0 | user-supplied; 2.2 MB |
| Omnizart | drum transcription | MIT | not stated | not used (licence unclear, Keras, needs Python to convert) |
| Magenta OaF Drums | drum transcription | Apache-2.0 | not stated | not used (licence unclear, TF1, trained on electronic kits only) |
| Separate-and-Detect | stems + transcription | MIT | MIT | not tested (latent diffusion, heavy, classes undocumented) |
| ADTLib | kick/snare/hi-hat | BSD-2 | BSD-2 | not tested (last commit 2018, TF1 + madmom) |

## Setup
Everything runs in .NET through `Microsoft.ML.OnnxRuntime` 1.22.0 on the CPU, without Python. The models are downloaded outside the
repository.
- **Beat This!:**
  - Our code computes the input, following `config.json`:
    - 22.05 kHz mono, the mean of both channels;
    - STFT n_fft 1024, hop 441 (50 fps), periodic Hann, centred with reflect padding;
    - magnitude / √1024;
    - the 513 × 128 mel filterbank shipped with the model;
    - `log1p(1000 · x)`.
  - The model runs in windows of 1500 frames (30 s) with 6-frame borders; overlapping frames keep the first window's value.
  - Beats and downbeats are the logits above 0 that are the maximum of 7 frames. Each downbeat is snapped to the nearest beat.
- **ADTOF:**
  - Input: raw mono audio at 44.1 kHz; the log-filtered spectrogram is inside the graph.
  - Output: activations at 100 fps for bass drum, snare, toms, hi-hat and cymbals with ride.
  - Hits: the authors' peak picking (madmom `NotePeakPickingProcessor`) with their thresholds 0.22 / 0.24 / 0.32 / 0.22 / 0.30.
- **Ground truth:** the owner's tabs, aligned to their recordings (#180).
  - Puppe and Too Late use the owner's own pins; the others use Auto-align's.
  - The tab's notes and bar starts are converted to audio time, and only the tab's span is counted.
  - Notes match within ±50 ms, bar starts within ±70 ms, one to one.
  - A tab is a human transcription and may simplify or differ (open hi-hat vs. crash, ride vs. hi-hat), so the scores are
    agreement with the tab, a lower bound for accuracy.
- **Fallback without a model:** onsets of the drums stem in three bands (kick 30–150 Hz, snare 150–2500 Hz, hi-hat 6–16 kHz),
  rise in dB above an adaptive threshold.

## Results (owner's PC: Intel i7-4810MQ, 4 cores, 2014)
**Reference: Puppe.** It has a good tab, the owner's own alignment and an HTDemucs drumless version (owner's suggestion).

### Beats and bars (Beat This!, full mix)
| Song | Downbeats vs. bar starts (F) | Bar 1 vs. the tab | Tempo (tracker / tab, per 16 bars) | Time |
|---|---|---|---|---|
| **Puppe** | **0.88** (P 0.88, R 0.88) | **+40 ms** | 115.4 / 117 throughout, once 58.8 (half) | 26 s |
| The Sea of Tragic Beasts | 0.84 | ±0 ms | 136.4 / 135, twice 142.9 | 24 s |
| Black Mammoth | 0.71 | +30 ms | 130–143 / 138–139; 69.8 and 63.8 / 132 and 127 (half) | 28 s |
| Too Late | 0.64 | +65 ms | 115.4–120 / 115–118 (follows the slower section) | 24 s |
| Far From Heaven | 0.62 | −1 ms | 187.5 / 185; 88–94 / 180–185 for 100 bars (half) | 27 s |

- **Bar 1** is found within ±65 ms on every song.
- **Tempo:** the tracker follows the tempo and its drift within a few BPM.
- **Half tempo:** its typical error is half the tempo (88–94 instead of 180–185) in half-time feels and breakdowns. Which of
  the two a tab writes is a notation choice; the import needs a "tempo ×2 / ÷2" choice.
- **Missed downbeats:** downbeat recall drops where the tracker loses the bar (half time); the beats themselves stay.

### Drums (ADTOF), F-measure against the tab
| Song | Kick | Snare | Toms | Hi-hat | Cymbals | Time |
|---|---|---|---|---|---|---|
| **Puppe, full mix** | **0.98** | **0.93** | 0.69 (10 in the tab) | 0.74 | 0.44 | 4 s |
| Puppe, drums stem | 0.98 | 0.97 | 0.55 | 0.53 | 0.34 | 4 s |
| The Sea of Tragic Beasts | 0.94 | 0.99 | 0.92 | 0.76 | 0.75 | 4 s |
| Black Mammoth | 0.96 | 0.95 | 0.89 | 0.53 | 0.73 | 4 s |
| Too Late, full mix | 0.94 | 0.95 | 0.83 | 0.51 | 0.79 | 4 s |
| Too Late, drums stem | 0.95 | 0.94 | 0.85 | 0.52 | 0.79 | 4 s |
| Far From Heaven (tab partly wrong) | 0.80 | 0.81 | 0.67 | 0.27 | 0.67 | 4 s |

- **Kick and snare** are nearly exact; hits are within a few ms of the tab (mean offset −4 to +6 ms).
- **Toms** are good where a song has them.
- **Cymbals and hi-hat:** they are often swapped (Puppe's verse: open hi-hats in the tab, cymbals in the model). Some of the
  "errors" are notation choices.
- **The full mix is as good as the drums stem** or better: the model was trained on full mixes, and the stem loses quiet
  hi-hats. Transcription needs **no drum removal**.

### Fallback without a model (bands on the drums stem)
| Song | Kick | Snare | Hi-hat |
|---|---|---|---|
| Puppe | 0.82 | 0.40 | 0.67 |
| Too Late | 0.73 | 0.42 | 0.09 |

The snare can't be told from toms and cymbals by band alone, and the hi-hat drowns in a dense mix. **Not worth shipping.**

## Conclusion
- **Beat This!** is bundled for the grid.
  - It gives bar 1, the beats and the tempo with its drift.
  - The review page lets the player fix the first downbeat, halve or double the tempo, and set the time signature.
  - The grid then becomes the song's bars, and the recording its backing track; Auto-align (#180) pins any remaining drift.
- **ADTOF** is the transcriber, user-supplied.
  - It runs on the full mix, so it needs no drum removal.
  - Its five classes map to kick, snare, toms (by pitch later), hi-hat and crash/ride.
- **Without ADTOF** the import still makes the grid: bars, tempo and the recording as backing track, with no notes. Notes then
  come from the editor or from recording on the kit (#72).
- **Size:** the Beat This! ONNX is 190 MB as fp32 (a WebGPU-oriented static rewrite). A smaller export (the `small0`
  checkpoint is 8 MB in PyTorch) would need Python to convert; a later chore.
