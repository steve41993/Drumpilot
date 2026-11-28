# ADR-0004: Fixed-millisecond timing presets

- **Status:** Accepted (2026-10-29); values eased in #113 (2026-11-06): Perfect Easy ±55, Normal ±40, Hard ±25, Pro ±15 ms, hit and missed windows +5 ms

## Context
Hits are rated Perfect / Early / Late / Missed. Windows can be fixed in milliseconds or relative to the tempo/subdivision.

## Decision
Fixed millisecond windows per difficulty preset (Easy / Normal / Hard / Pro, plus Custom), **independent of tempo**, capped at
45 % of the distance to neighbouring notes of the same instrument group. Values: see [judging.md](../judging.md).

## Consequences
- What players perceive as tight timing is roughly constant in ms, so ratings stay comparable across tempos.
- Very fast passages are protected by the capping rule.
- The signed offset is always stored, so statistics do not depend on preset choice.
