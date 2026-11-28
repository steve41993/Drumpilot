# Spike: horizontal beams and number-only triplets (Krafs.Publicizer)

**Question:** can Drumpilot render drum-book style beams (horizontal, no slope) and triplets without a bracket when the beam
already groups them, without forking alphaTab 1.8.4?

**Status:** moved into the product as `src/Drumpilot.Notation/DrumScoreBarRenderer.cs` (#93,
[ADR-0007](../../docs/decisions/ADR-0007-alphatab-drum-renderer.md)); this folder is the record of the experiment.

**Answer: yes.** `FlatBeams/` renders four triplet fills (the user's reference example) once with stock alphaTab
([before.png](before.png)) and once with a subclassed renderer ([after.png](after.png)).

## How it works
- [Krafs.Publicizer](https://github.com/krafs/Publicizer) 2.3.2 (MIT, build-time only) makes alphaTab's internal types usable from
  our code: `<Publicize Include="AlphaTab" IncludeVirtualMembers="false" />`. Virtual members must stay `protected`, otherwise
  overriding them fails with CS0507. At runtime .NET 10 accepts the subclass (`IgnoresAccessChecksTo`, emitted by Publicizer).
- `FlatBeamScoreBarRenderer : ScoreBarRenderer` overrides two methods:
  - `GetFlagTopY` / `GetFlagBottomY`: every beat of a beam group returns the stem end of the group's outermost note. alphaTab
    slopes a beam from the first to the last stem end, so equal ends give a horizontal beam. Only the beam side may be
    flattened (top for stems up, bottom for stems down): the other method is where the stem leaves the notehead, and flattening
    it too gave every stem the length of the group's longest one (first attempt, spotted by the owner). Beams, flags, tuplet numbers and
    the vertical space reservation (`CalculateBeamingOverflows`) all derive from these methods, so nothing else collides.
  - `PaintTuplets`: a 3:2 tuplet that is exactly one beam group without rests draws only its "3" above the beam; all other
    tuplets fall back to alphaTab's private bracket painter (reachable through the publicizer).
- `FlatBeamScoreBarRendererFactory` replaces the `ScoreBarRendererFactory` in `AlphaTab.Environment.DefaultRenderers`
  (global, once at startup), keeping its effect bands.

About 90 lines, no fork, no patched DLL. Risk: it depends on alphaTab internals (method names, `BeamingHelper`), so an alphaTab
upgrade must re-run the rendering tests; the version is pinned anyway.

## Findings beyond the beams
- **Stem direction:** alphaTab uses classical pitch rules in bars where only one voice has notes, so toms/snare above the middle
  line got stems **down** (see before.png; also in the app). Fixed in `ScoreConverter` with the public
  `Beat.PreferredBeamDirection`: hands always up, feet always down.
- **Accents:** alphaTab places accents on the notehead side (opposite the stem). With stems up they end up under the
  notehead, while drum notation puts them above the beams. Moving them inside alphaTab would mean overriding the beat glyph
  creation; drawing them as Drumpilot overlays (like the hi-hat "o"/"+") fits better.
- Variant "all beams at one fixed height" is possible with the same override (clamp the returned Y to a staff line); the
  reference example uses per-group height, which is what the spike does.

## Coloured noteheads for live feedback
Question from the owner: can the **whole notehead** be coloured (as in the mockups) instead of rings around it?
[coloured-heads.png](coloured-heads.png) and [coloured-heads-fills.png](coloured-heads-fills.png) answer it with `ColouredHeads.cs`:
the score is rendered once more per judgement colour with `NoteStyle` colours on the noteheads, and the notehead rectangle of a
judged note is copied from that render over the normal page. Same layout, same glyph (x, circled x, diamond, ghost), crisp
anti-aliased edges; stems, accents and staff lines inside the rectangle stay black because they are identical in both renders.
In the app this stays an overlay (no re-render per hit): the coloured layers are rendered once in the background, and the
view draws the notehead rectangles of judged notes from them at 60 fps. Ghost parentheses keep their colour (outside the
notehead bounds), which reads fine.

Run: `dotnet run --project spikes/flat-beams/FlatBeams -- <output dir>`
