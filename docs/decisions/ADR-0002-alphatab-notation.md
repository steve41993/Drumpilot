# ADR-0002: alphaTab for notation, import and SoundFont playback

- **Status:** Accepted (2026-10-29, spikes #4 and #7)

## Context
Drum notation engraving (beaming, voices, tuplets, flams, articulations) and importing Guitar Pro / MusicXML / MIDI are a lot
of work. alphaTab (MPL-2.0) does all of this, offers a .NET build that renders through **AlphaSkia** (its own Skia binding),
and includes a SoundFont synthesizer (alphaSynth). smart-beat is built on alphaTab as well.

## Decision
Use alphaTab (1.8.x) in `Drumpilot.Notation` for import and rendering, behind our own interfaces. The Core domain model
stays independent; adapters convert in both directions.

Spike results ([spikes/alphatab-avalonia/FINDINGS.md](../../spikes/alphatab-avalonia/FINDINGS.md)):
1. A 100-bar drum score renders in ≈ 0.5 s, and the Avalonia play view with cursor and overlays runs at 60 fps.
2. Notehead bounds are available in page coordinates (`BoundsLookup`).
3. Drum articulations survive a GP7 round trip; staff positions are configurable per articulation (`StaffLine`).
4. `LayoutMode.Horizontal` provides the single-line scroll layout; `BarsPerRow` and `Scale` provide measures per system and zoom.
5. Maintenance: active (releases with .NET packages, weekly alpha builds).

alphaSynth renders into our own ASIO mixer through a custom `ISynthOutput` (spike #7: synth onsets within mean −0.35 ms / SD 1.47 ms of the click grid, no underruns at 128 frames).

**Live feedback is drawn as our own overlays** on top of the alphaTab bitmaps. Native note colouring requires a full
re-render (214 ms for 100 bars) and is only used for static views.

## Consequences
- Much less engraving and import work. We depend on alphaTab's .NET release cadence; versions are pinned centrally.
- MPL-2.0 is file-level copyleft: changes to alphaTab files must be published, but our own code is unaffected.
- The custom Skia renderer fallback is not needed. If alphaTab ever becomes unmaintained, the overlay layer and the Core model are
  independent of it, which limits the blast radius.
