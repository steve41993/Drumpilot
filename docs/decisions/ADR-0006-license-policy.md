# ADR-0006: Dependency license policy

- **Status:** Accepted (2026-10-29)

## Context
The project is personal for now but may be released as open source with a donation option. Re-licensing later is painful
if incompatible dependencies creep in.

## Decision
- Allowed: MIT, BSD, Apache-2.0, MPL-2.0, LGPL (dynamically linked), zlib, CC0/CC-BY for content.
- Not allowed: GPL/AGPL code, **non-commercial (NC) licenses** for code, models or content (e.g. CC BY-NC model weights,
  PolyForm Noncommercial), proprietary SDK headers (ASIO SDK). ASIO is accessed through NAudio's COM interop.
- Bundled SoundFonts, samples and exercises must have redistributable licenses (e.g. GeneralUser GS, FluidR3 (MIT)).
- Every new dependency is added to the table in [architecture.md](../architecture.md#dependencies) with its license, and a shipped
  one also to [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md); `tools/licenses/Update-ThirdPartyLicenses.ps1` then collects
  its licence text and notices into `licenses/`, which is installed next to the exe (added 2026-11-28, #81).
- Projects used as inspiration (e.g. smart-beat) contribute **ideas only**, never code.
- **User-supplied files** (own SoundFonts, an own HTDemucs model for drum removal, [ADR-0008](ADR-0008-drum-removal.md)) are not
  bundled dependencies: the user downloads and selects them under their own licence. The app never downloads or ships them, and
  it states their licence where they are chosen (added 2026-11-09, owner decision on #137).

## Consequences
- Some AI models (audio → notation) may be unusable; backlog research must check weight licenses.
- A license audit is part of the OSS release preparation. Done for 0.1.15 (#81, 2026-11-28): Drumpilot itself is
  GPL-3.0-or-later; every shipped part, including the libraries compiled into pdfium.dll and the font embedded in alphaTab, is
  in THIRD-PARTY-NOTICES.md with its licence files in `licenses/`; the LGPL source of SoundTouch.Net goes with each GitHub release.
