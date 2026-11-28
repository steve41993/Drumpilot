# Vision

Drumpilot helps a drummer with an electronic kit practise **timing**, **dynamics** and **repertoire** by listening to
every hit (MIDI) and giving immediate, precise and honest feedback directly on the sheet music.

It is inspired by Beatlii and by smart-beat (see [ideas.md](ideas.md)) but is not a clone. Its focus is:

1. **Accurate measurement.** The audio clock is the master clock, latency is calibrated, and the signed offset of every hit in ms is recorded.
2. **Deliberate practice.** Technique exercises have BPM goals and pass rules, songs can be split into practisable sections, and
   tools like the tempo trainer, wait mode and gap click are built in.
3. **Real notation.** Proper drum notation (sticking, accents, ghosts, flams, open/closed hi-hat …), not just a note highway.

## Practice types
| Type | Goal | Source |
|---|---|---|
| **Technique** | Reach a *BPM goal* (e.g. 160 BPM) using the pass rule, then move on to the next exercise | Bundled courses, editor, exported song sections |
| **Song** | Play at the *original tempo* | Import (GP, MusicXML, MIDI), editor |

A section of a song (e.g. a difficult fill) can be **exported as a Technique exercise** with its own BPM goal.

Technique exercises are available both as a **free library** and in **courses** (ordered paths where the next exercise unlocks
once the BPM goal of the current one is reached; unlocks can be overridden).

## Modes
| | Practice | Perform |
|---|---|---|
| Purpose | Learn and fix | Play it like on stage |
| Live feedback | Coloured noteheads, counters; offset in ms as a tooltip on the note | The same as Practice (owner, #40) |
| Tools | Loop A–B / section, tempo trainer, wait mode, gap click, count-in | Count-in only; the notated drums are silent (owner, #40); the metronome, band and backing track play as the song's mix has them, the same as in Practice (owner, #167); the whole song at the goal tempo (original tempo, a technique's BPM goal), tempo locked, judged at Pro. Esc stops at once, Space only when held for 1 s; a stopped run is not graded |
| Scoring | Optional | An overall grade F–S at the end from timing, dynamics, consistency and ornaments ([judging.md](judging.md#perform-grade), #51), the best one shown in the library; courses need at least an A |

## UX principles
- **Hands stay on the sticks.** During practice, nothing should require the mouse. Frequent actions need keyboard shortcuts,
  and later the kit itself can act as a remote control (backlog).
- **Keyboard-first and discoverable.** A central command registry defines every command and its default shortcut. Shortcuts
  appear in tooltips and menus, and a cheat sheet (`?` / F1) lists the shortcuts of the current view. Every new view adds
  its commands to the registry (#83).
- **Honest feedback.** Timing is measured exactly as played. Personal tendencies such as rushing are shown, not compensated
  away (see [judging.md](judging.md#research-background-2026-10-29)).
- **Notation first.** Feedback is drawn directly on real notation (coloured noteheads), not in a separate note highway; details such as the offset in ms are a tooltip, so the notation stays readable.
- **The mockups are the spec.** The real app follows [the mockups](mockups/) as closely as possible, in design and in features
  (owner, 2026-10-30). Controls whose feature belongs to a later issue are already placed where the mockup shows them, disabled
  with a tooltip naming the issue. Deviations are discussed with the owner, and the mockup is updated when one is agreed.

## Decisions record
Decided in the planning Q&A on 2026-10-29. Changes are recorded as ADRs in [decisions/](decisions/).

| Topic | Decision |
|---|---|
| Platform / UI | .NET 10, Avalonia (Skia rendering). Windows-only device code sits behind interfaces ([ADR-0001](decisions/ADR-0001-avalonia-ui.md)) |
| Audience | Personal first; possible open-source release with a donation option later |
| Licensing policy | Dependencies must be MIT/BSD/Apache/MPL/LGPL; no GPL, no non-commercial (NC) licenses, no ASIO SDK headers ([ADR-0006](decisions/ADR-0006-license-policy.md)) |
| Content sources | Step-grid editor, bundled exercises, Guitar Pro (GP3–7/GPX), MusicXML, MIDI, PDF sheets (clean, computer-drawn notation, #73); OMR of scans and audio-to-notation in the backlog. TuxGuitar .tg: backlog (GP covers the use case). Import via file dialog and watch folder; repeats kept as written, cursor follows play order |
| Library | Files are opened → previewed/reviewed → optionally added to the local library (stores the original file + parsed data) |
| Playback | Metronome, SoundFont playback (drum reference and full arrangement, TuxGuitar-like), backing track audio. Pass-through of hits is the lowest priority. Metronome: classic sounds, spoken count-in, visual metronome, custom samples. Reference drums: GM SoundFont (SFZ kits in backlog) |
| Hardware | Generic mapping profiles + learn wizard, GM default. Developer kit: Alesis Crimson II (custom note map). More presets later |
| Timing | Fixed-ms difficulty presets, independent of tempo ([judging.md](judging.md), [ADR-0004](decisions/ADR-0004-timing-presets.md)) |
| Velocity | Dynamics judged by relative contrast; consistency statistics; scoring optional |
| Notation | All common drum notation: sticking L/R, accent, ghost, flam, drag, buzz, open/closed HH, rimshot, cross-stick, bell, choke. Staff positions follow Weinberg/PAS, adjustable per instrument. Hi-hat "o" on open and "+" where it closes (automatic after an open hi-hat, or set manually); sticking below the staff by default, above the notes as an option (#92). Drum-book engraving: horizontal beams, a plain "3" over beamed triplets, accents above the beams (#93); one voice with all stems up, kick and hi-hat foot included (#94) |
| Latency | Hardware-based compensation (ASIO + module latency) by default; optional tap test split into hardware vs. personal part; manual fine-tune; personal rushing is never compensated silently (#28) |
| Play view | Page + moving cursor (default), horizontal scroll (switchable); page flip when the last system starts; zoom + measures per system; fullscreen (F11) and second-monitor support |
| Live feedback | The whole notehead is coloured by its judgement; offset in ms, judgement and position as a tooltip on the note (no offset markers in the notation, 2026-10-30); counter bar (Missed / Early / Perfect / Late / Wrong), plus live accuracy %, live mean offset and Perfect streak |
| Practice tools | Loop A–B/section (transition configurable, seamless default); tempo trainer: step after clean loops + burst training; wait mode; gap click: fixed, random, progressive, beat-level |
| Perform result | Letter grade F–S plus detail scores (timing, dynamics, consistency, ornaments; #51) |
| Wrong pad | Strictness setting: lenient (instrument groups) / strict (exact zone) |
| Extra hits | Count as *Wrong*, drawn as grey ghost marks |
| Hi-hat | Open vs closed judged via pedal CC (half-open counts as open) |
| Ornaments | Main note timed; grace notes checked within a window before it |
| Pass rule | ≥ 90 % accuracy and 0 missed in 3 consecutive runs (configurable) |
| Backing sync | Tempo map from the imported file + start offset; pitch-preserving time-stretch |
| Editor | Step grid + live notation preview |
| Statistics | Session summary, timing histograms/drift, long-term history, goals and streaks. Session = calendar day, run = play→stop |
| Localization | Resource-based (resx); English only at first |
| Data | Single user, local SQLite ([ADR-0003](decisions/ADR-0003-sqlite.md)); one-click backup/restore |
| Theme | Light (default) + dark |
| Notation engine | alphaTab 1.8.x, accepted after spike #4; live feedback drawn as overlays ([ADR-0002](decisions/ADR-0002-alphatab-notation.md)) |

## Distribution
Open source under the **GNU General Public License, version 3 or later** (owner decision on #81, 2026-11-28; first MIT, changed
the same day before anything was published; v3 because the Apache-2.0 parts it ships are not compatible with v2), with the licence audit of all shipped parts in
`THIRD-PARTY-NOTICES.md`. The name stays **Drumpilot**. Development stays on the private Gitea; a public GitHub repository
(github.com/steve41993/Drumpilot) gets a fresh history with one commit per release, so the history before it stays private,
and carries the releases. Donations go through PayPal and GitHub Sponsors. A winget package follows (#176).
