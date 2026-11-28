# Spike #4: alphaTab .NET inside Avalonia

**Result: alphaTab is accepted as the notation engine** ([ADR-0002](../../docs/decisions/ADR-0002-alphatab-notation.md)).
The fallback (custom Skia renderer) is not needed.

Date: 2026-10-29 · alphaTab **1.8.4** (stable, 2026-07-05) · AlphaSkia 3.5.147 · Avalonia 12.1.4 · .NET 10

## Projects
| Folder | Purpose |
|---|---|
| `ApiProbe/` | Lists alphaTab's public API via reflection (`dotnet run -- <filter> x`, `dotnet run -- --resources`) |
| `RenderProbe/` | Headless checks: render time, note bounds, native note colouring, page/horizontal layout, GP7 export → import round trip, optional import of files in `testdata/private/` |
| `PlayViewSpike/` | Avalonia window: 100-bar drum score, cursor driven by a clock, simulated hits shown as overlays, frame-time log (`--auto` saves a screenshot and exits) |
| `groove.atex` | 4-bar test groove in alphaTex (hi-hat/snare/kick, toms, crash, ride bell, open hi-hat) |

![Play view spike](playview-spike.png)

## Answers to the spike questions
| Question | Answer |
|---|---|
| Maintenance of the C# target | **Active.** Every alphaTab release ships the .NET packages (`AlphaTab`, `AlphaTab.Windows`); 1.9 alpha builds appear weekly (latest 2026-10-18). License MPL-2.0. |
| Renders a drum score inside Avalonia? | **Yes.** Engine `skia` renders to `AlphaSkiaImage` partials (RGBA8888 premultiplied). They are copied into Avalonia `WriteableBitmap`s (`PixelFormat.Rgba8888`, `AlphaFormat.Premul`) and drawn with `DrawingContext.DrawImage`. |
| Performance | 4 bars: first render ≈ 220 ms (JIT warm-up), re-render **5–6 ms**. 100 bars: load 423 ms, first render 498 ms (52 partials), re-render 214 ms, bitmap conversion 56 ms. Playback view with cursor + overlays: **60 fps** (median frame 16.7 ms, p99 33 ms; one 115 ms hitch during warm-up). |
| Note bounds for overlays? | **Yes.** `Settings.Core.IncludeNoteBounds = true` → `ScoreRenderer.BoundsLookup` → systems → bars → beats (`OnNotesX`, `VisualBounds`) → notes (`NoteHeadBounds`). All coordinates are absolute in page space, matching the partial positions. `Beat.AbsolutePlaybackStart` (ticks, 960 per quarter) maps beats to time. |
| Colouring individual notes | Possible natively (`note.Style = new NoteStyle(); note.Style.Colors.Set(NoteSubElement.StandardNotationNoteHead, color)`), but it needs a re-render (214 ms for 100 bars). **Decision: live feedback is drawn as our own overlays**; native colouring stays available for static views (e.g. the run summary). |
| Drum articulations | `\articulation defaults` gives the GP7 percussion set. Each `InstrumentArticulation` has `ElementType`, `OutputMidiNumber`, `StaffLine`, `NoteHeadDefault`, `TechniqueSymbol`. **Staff positions are per articulation (`StaffLine`)**, so Weinberg/PAS positions and per-kit customisation (#12) are configuration. |
| GP import keeps articulations? | **Yes** for a GP7 export → import round trip (all 9 articulations, MIDI numbers, staff lines and noteheads identical). Real GP3–5/GPX files: **pending**. The owner can put files into `testdata/private/` and run `RenderProbe`. |
| Single-line layout (scroll mode) | **Yes.** `LayoutMode.Horizontal` renders one system (1703 px wide for 4 bars). |
| Measures per system / zoom | `Display.BarsPerRow` and `Display.Scale` cover #11 directly. |

## Notes for the implementation (M1/M2)
- Call `AlphaTab.Environment.EnableAlphaSkia(new ArrayBuffer(fontBytes), null)` once at startup. The Bravura music font is embedded in the alphaTab assembly (`AlphaTab.Platform.Skia.Bravura.otf`).
- Set `Core.UseWorkers = false` and render on a background thread; create the bitmaps on the UI thread.
- Drum tracks need `\clef neutral` (or the clef set in the model); otherwise a treble clef is drawn.
- Hands and feet must be written as **two voices** (stems up/down). The test groove uses one voice, so its stems are mixed.
- `RenderScore` followed by `Render` emits all partials again, so the consumer must replace, not append.
- At `Scale = 1.5` the gap between 16th beams renders light grey (anti-aliasing); check other scales in M1.
- Converter Core model → alphaTab: generating alphaTex works; building `Score` objects directly is the cleaner option and is evaluated in #11.

## Not covered (moved to later issues)
- MusicXML import of percussion parts (M4, #34)
- Owner's real Guitar Pro files (`testdata/private/`, #33)
- alphaSynth audio routed into our ASIO mixer (#7)

## Addendum: the owner's real Guitar Pro files (2026-10-29)
24 files in `testdata/private/` (git-ignored, copyright): 16 × GP5, 2 × GP4, 1 × GP3, 2 × GPX, 3 × GP7 (`.gp`).
`RenderProbe` analyses each file and renders the first 8 bars of the drum track to `bin/.../out/private-*.png` (local only).

| Result | Details |
|---|---|
| **All 24 files load** | typically 10–100 ms; GP7 files 0.2–1.8 s (zip + XML) |
| **22 / 22 files with drums import** | the 2 files without a drum track are guitar-only (no percussion staff, no channel 10) |
| GP3/4/5/GPX drum notes | **no articulation table**; `Note.PercussionArticulation` is the plain **GM MIDI note number** (35/36 kick, 37 side stick, 38/40 snare, 42/44/46 hi-hat, 49/57 crash, 51/53/59 ride, 52 china, 55 splash, 41–50 toms, 54 tambourine, …) |
| GP7 drum notes | full articulation table (95 entries, e.g. `Snare/38`, `Charley/42`), index into `track.PercussionArticulations` |
| Unknown articulation `-1` | appears on a few grace notes (1–19 per song); rendered far below the staff → must be flagged in the import review |
| **Voices** | **every** drum track uses a single voice (hands + feet mixed, stems mixed) → our converter splits into two voices |
| Expression | ghost notes in 3 songs (up to 373), accents rare, grace notes/flams in 6 songs |
| Structure | tempo changes (up to 5), section markers (up to 14), repeats (up to 11) |
| Rendering | notation is readable; clef and tempo/section markers are correct. alphaTab adds a "rendered by alphaTab" footer, which has to be disabled. Intros can be several bars of rest, so songs need a start-bar option |
