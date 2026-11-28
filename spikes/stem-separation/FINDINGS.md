# Spike #137: stem separation for drum removal

**Question:** how can the drums be removed from (or turned down in) a backing track, under the licence policy
([ADR-0006](../../docs/decisions/ADR-0006-license-policy.md))? How fast is it on the owner's PC, and how much of the drums is left?

**Answer:** Spleeter 4stems ships with the app as a fallback (owner: 2/5). The htdemucs_ft drums specialist is the model the user downloads and selects themselves (owner: 4/5). Both run through
ONNX Runtime in .NET. A song is separated once, in the background, and the result is stored next to the backing track.
See [ADR-0008](../../docs/decisions/ADR-0008-drum-removal.md).

## Licences
| Model | Code | Weights | Verdict |
|---|---|---|---|
| Spleeter 4stems (Deezer) | MIT | MIT. The JOSS paper says "source code and pre-trained models … distributed under a MIT license". Trained on Deezer's internal data. [spleeter#898](https://github.com/deezer/spleeter/issues/898) asks for confirmation and has no answer. | **Can be bundled** |
| ONNX export [Best-Practice/spleeter-4stems-onnx](https://huggingface.co/Best-Practice/spleeter-4stems-onnx) | graph derived from sherpa-onnx (Apache-2.0) | Deezer's weights (MIT) | Can be bundled. Apache-2.0 and MIT are both allowed. |
| HTDemucs (Meta) | MIT | **Research only.** The author (adefossez) wrote in [demucs#327](https://github.com/facebookresearch/demucs/issues/327): "The model weights are not covered by the MIT license, and are provided only for scientific purposes" (because of the MusDB training data, [#267](https://github.com/facebookresearch/demucs/issues/267)). The ONNX export on Hugging Face says "MIT", but that tag doesn't change it. | **Must not be bundled.** The user can add it themselves (owner decision 2026-11-09). |
| Open-Unmix | MIT | umxl is CC BY-NC-SA. umxhq is trained on MusDB. | Not allowed |
| BS-RoFormer / MDX (UVR community) | various | Trained on MusDB and other sets; licence unclear | Not allowed |

## Setup
- **Runtime:** `Microsoft.ML.OnnxRuntime` 1.22.0 (MIT), CPU execution provider. Decoding uses Media Foundation and the WDL resampler to 44.1 kHz stereo, as the app does.
- **Spleeter:** `{drums,bass,other,vocals}.fp16.onnx`, 4 × 19.7 MB. The metadata confirms ELU activations.
  - Our C# code does the STFT: 4096 / hop 1024, periodic Hann, 3072 zeros in front.
  - Each network takes the magnitudes of the first 1024 bins (up to 11 kHz) in blocks of 512 frames.
  - Masks are each stem's square over the sum of the squares. Above 1024 bins each frame uses its mean mask.
  - The inverse uses weighted overlap-add. Drumless = the mix × (1 − drums mask).
- **HTDemucs:** `htdemucs_fp16weights.onnx`, 166 MB, with the STFT inside the graph.
  - Input is raw stereo in 7.8 s segments (343 980 samples) with 25 % overlap and linear fades.
  - Drumless = bass + other + vocals.
- **Bleed measure:** the HTDemucs drums stem marks the drum hits for each band (the loudest 10 % of frames).
  - "Removed at drum hits" is how much band energy left the mix in those frames. Higher means more of the drums is gone.
  - "Removed elsewhere" is the same in the frames where the drums are quietest (50 %). This is what was taken from the other instruments; lower is better.
  - The measure is biased towards HTDemucs, which is also the reference. Listening is the real test.

## Results (owner's PC: Intel i7-4810MQ, 4 cores / 8 threads, 2014; 32 GB)
Loading takes 0.3 s for Spleeter and 14 s for HTDemucs.

| Song (≈ 4.6 min) | Spleeter | HTDemucs |
|---|---|---|
| Rammstein: Puppe | 39.7 s (6.9× real time) | 224 s (1.2×) |
| Fit For An Autopsy: Black Mammoth | 37.5 s (7.4×) | 219 s (1.3×) |
| Radio | 34.8 s (8.0×) | 218 s (1.3×) |

Bleed, "removed at drum hits / removed elsewhere" in dB:

| Song | Band | Spleeter | HTDemucs |
|---|---|---|---|
| Puppe | kick 40–120 Hz | 14.5 / 0.2 | 12.0 / 0.1 |
| | snare 150–400 Hz | 5.6 / 0.0 | 6.2 / 0.0 |
| | cymbals 6–16 kHz | 11.9 / 0.2 | 8.5 / 0.1 |
| Black Mammoth | kick | 11.7 / **2.1** | 9.7 / 0.1 |
| | snare | 3.8 / 0.7 | 8.1 / 0.2 |
| | cymbals | 13.0 / **4.7** | 13.7 / 1.4 |
| Radio | kick | 14.5 / 0.5 | 11.8 / 0.2 |
| | snare | 9.0 / 0.3 | 9.0 / 0.2 |
| | cymbals | 13.0 / 1.4 | 15.4 / 0.8 |

## Conclusions
- **Speed:**
  - Neither model is real-time on this PC, and both are fine for a one-off job in the background.
  - Spleeter takes about 40 s per song. HTDemucs takes about 3.7 min, about the length of the song.
  - The result is stored, so playback costs nothing.
- **Quality:**
  - Both remove 10–15 dB of kick and cymbals at the hits. The snare body (150–400 Hz) is the hardest for both, at 4–9 dB.
  - Spleeter takes more away from the other instruments. On the dense metal mix (Black Mammoth) it removes 4.7 dB of the high band where the drums are quiet, so distorted guitars lose their top.
  - Spleeter's mask also stops at 11 kHz; above that it uses each frame's mean.
  - HTDemucs is cleaner, as its published SDR (drums ≈ 9.5 dB vs ≈ 6.7 dB) suggests.
- **Neither is perfect:** a snare ghost remains. "Drums at 0–30 %" (turning the drums down rather than out) hides the leftovers better than muting them.
- **Storage:** the app only needs the drumless version. A drum level `g` is `g × original + (1 − g) × drumless`, because original = drums + drumless.
- **Memory:** Spleeter holds the whole song (4 × 88 MB of estimates for 4.6 min). HTDemucs works in 7.8 s segments.

## Owner's listening verdict (first round)
- **Spleeter: 2/5.** Drum sounds remain in the drumless track, and the drums-only track isn't good either.
- **HTDemucs: 4/5.** There are no drums in the drumless track, and the drums-only track is listenable. It isn't DAW stems, but it's
  good enough for practice. For re-recording it's probably solid but not "mind-blowing".

## Tuning HTDemucs (second round)
- **ft:** the htdemucs_ft **drums specialist** (`htdemucs_ft_drums_fp16weights.onnx`, 166 MB, StemSplitio export, same I/O). Only
  its drums row is used, and drumless = the mix less the drums, so the other instruments stay exactly as recorded.
- **ft-hq:** the specialist plus 50 % overlap (instead of 25 %) and 2 shifts. The song is separated twice, the second time 0.25 s
  later, and the two passes are averaged (Demucs' `--shifts`). That costs 1.5 × 2 = 3× in theory and 2.7× as measured.

| Song | HTDemucs | ft | ft-hq |
|---|---|---|---|
| Puppe | 224 s | 219 s | 619 s |
| Black Mammoth | 219 s | 221 s | 593 s |
| Radio | 218 s | 222 s | 593 s |

The bleed measure (removed at hits / elsewhere, dB) uses each run's own drums stem as the reference:

| Song | Band | ft | ft-hq |
|---|---|---|---|
| Puppe | kick / snare / cymbals | 12.2 / 6.2 / 8.4 · elsewhere 0.0 | 12.3 / 6.2 / 8.4 · 0.0 |
| Black Mammoth | kick / snare / cymbals | 9.3 / 7.7 / 12.9 · elsewhere ≤ 1.4 | 9.4 / 7.7 / 13.2 · ≤ 1.4 |
| Radio | kick / snare / cymbals | 11.7 / 8.8 / 14.8 · elsewhere ≤ 0.8 | 11.7 / 8.8 / 15.5 · ≤ 0.8 |

ft-hq adds at most 0.7 dB at 2.7× the time. The measure can't hear artefacts, so listening decides.

## Listening files (owner)
The spike wrote `<song>.{spleeter,demucs}.{nodrums,drums}.wav` for the three songs. `--mp3` turned them into 192 kbit/s MP3s for
listening, in `DownloadsDrumpilot stem test` on the owner's PC (not in the repo).

## How to run
```
dotnet run -c Release -- <models dir> <out dir> <audio file>...
dotnet run -c Release -- --mp3 <out dir> <mp3 dir>
```
`<models dir>` holds `spleeter/{drums,bass,other,vocals}.fp16.onnx` (from Best-Practice/spleeter-4stems-onnx) and
`demucs/htdemucs_fp16weights.onnx` (from StemSplitio/htdemucs-onnx). The model files are not in the repository.
