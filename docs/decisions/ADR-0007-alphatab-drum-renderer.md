# ADR-0007: Drum engraving through a publicized alphaTab renderer

- **Status:** Accepted (2026-10-30, #93)

## Context
alphaTab (ADR-0002) engraves drums like any pitched instrument:
- Beams are sloped from the first to the last stem end.
- Stem direction follows pitch rules in single-voice bars.
- Every full tuplet gets a bracket.
- Accents go on the notehead side.

Drum method books instead use horizontal beams with hands stems up and the beams on top, a plain "3" over beamed triplets,
and accents above the beams (owner's reference: four triplet fills). alphaTab has no settings for this, and its renderer
classes are `internal`.

Options considered:
1. **Fork alphaTab:** the .NET build is transpiled from TypeScript with alphaTab's own toolchain, so a fork means maintaining
   that pipeline and MPL obligations for the modified files.
2. **Runtime patching (Harmony):** fragile on new .NET versions; inlining can bypass patches.
3. **Subclass the internal renderer:** use Krafs.Publicizer (MIT, build-time only), which compiles against a copy of
   alphaTab with internals made public and emits `IgnoresAccessChecksTo`.

## Decision
Option 3. `DrumScoreBarRenderer : ScoreBarRenderer` (in `Drumpilot.Notation`) replaces alphaTab's standard-notation
renderer factory in `AlphaTab.Environment.DefaultRenderers` at startup:
- `GetFlagTopY` / `GetFlagBottomY` return the outermost stem end of a beam group on the beam side only, which makes the beams
  horizontal while every stem keeps its own length.
- `PaintTuplets` draws only the number for a 3:2 tuplet that is exactly one beam group without rests. Other tuplets fall back
  to alphaTab's bracket painter.
- `StemSideEnd` reports the exact stem/beam end (plus a tuplet number) so Drumpilot's overlays (accents, hi-hat "o"/"+",
  sticking) stack beyond it.

The converter sets `Beat.PreferredBeamDirection` (public API) to up; since #94 all notes, feet included, are one voice with stems
up. Accents are Drumpilot overlays.

`<Publicize Include="AlphaTab" IncludeVirtualMembers="false" />`: virtual members stay `protected`, so they can be overridden
(otherwise CS0507).

## Consequences
- No fork, about 100 lines of drum-specific code in one class.
- Depends on alphaTab internals (method names, `BeamingHelper`, `TupletGroup`). The alphaTab version stays pinned; an upgrade
  must re-run the notation tests (`EngravingTests` check beams, stems, triplets and accents through `NoteLayout.StemEnd`).
- Publicizing exposes alphaTab's own `Math` class, so `System.Math` and `AlphaTab.Core.EcmaScript.Math` can clash; avoid
  wildcard `using AlphaTab.Core.EcmaScript`.
- Validated in [spikes/flat-beams](../../spikes/flat-beams/FINDINGS.md).
