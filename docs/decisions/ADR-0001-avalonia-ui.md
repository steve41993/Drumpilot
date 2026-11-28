# ADR-0001: Avalonia as UI framework

- **Status:** Accepted (2026-10-29)

## Context
The app needs a desktop UI with a high-frequency custom-drawn notation view (cursor, coloured notes and offset markers at
display rate), charts and ordinary forms. Candidates: Avalonia, WPF, WinUI 3, Blazor Hybrid.

## Decision
Use **Avalonia** (latest stable) with CommunityToolkit.Mvvm.

## Consequences
- Skia-based rendering suits custom notation drawing and matches alphaTab's SkiaSharp renderer.
- Cross-platform in principle. Device access (ASIO, MIDI) stays Windows-specific behind interfaces in `Drumpilot.Audio`/`Drumpilot.Midi`.
- Developers must use Avalonia idioms, which differ from WPF in places (styles, `CompositionTarget` equivalents).
