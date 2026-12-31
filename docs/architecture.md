# Architecture

> Status: **target architecture**. Parts marked *(spike)* are validated or revised by the M0 spikes; results go into ADRs.

## Solution layout
```
Drumpilot.slnx
├─ src/
│  ├─ Drumpilot.Core        Domain model, judging engine, practice & progression rules, the bundled starter library (Content, #56) (no UI/IO)
│  ├─ Drumpilot.Audio       ASIO output, mixer, master clock, metronome, synth bridge, backing tracks
│  ├─ Drumpilot.Midi        MIDI input, timestamps, mapping profiles, learn mode, hi-hat CC
│  ├─ Drumpilot.Notation    alphaTab adapter: Core model <-> alphaTab, rendering, note bounds, importers
│  ├─ Drumpilot.Data        SQLite (EF Core): library, sessions, hit logs, settings, profiles
│  └─ Drumpilot.App         Avalonia UI (MVVM), localization, themes, charts
└─ tests/
   ├─ Drumpilot.Core.Tests
   ├─ Drumpilot.Midi.Tests
   ├─ Drumpilot.Notation.Tests
   └─ Drumpilot.Data.Tests
testdata/
├─ public/     synthetic, self-made test files (committed)
└─ private/    the owner's own files, e.g. Guitar Pro tabs (git-ignored, copyright)
```

Dependency direction: `App → (Audio, Midi, Notation, Data) → Core`. Core depends on nothing.

## Domain model (Core)
Implemented in `Drumpilot.Core/Music` (#9). All types are **immutable records**; edits create new instances, which makes
undo/redo in the editor a stack of snapshots.

```
Song ─┬─ SongMetadata (title, artist, tags)
      ├─ InitialTempoBpm
      ├─ Sections [name, first..last written measure]      e.g. "Intro", "Verse", "Fill bar 12"
      └─ Measures [] ─┬─ TimeSignature (4/4, 7/8, …)
                      ├─ TempoMarks [offset, bpm]
                      ├─ RepeatStart · RepeatCount · Volta [passes] · Marker (Segno/Coda/Fine) · Jump (D.C./D.S./To Coda …)
                      └─ Notes [] : offset (ticks in measure) · DrumInstrument · Zone · Dynamic · Articulation · Sticking
```
- **Onset-based:** a note is a hit at an offset; there is no stored duration and no voice. Notated durations are derived by the
  notation adapter, which writes everything in one voice with stems up (#94). This matches the step-grid editor and
  judging, and imported files (always one mixed voice, see spike #4) don't carry useful voice information anyway.
- **Ticks:** 960 per quarter (`Ticks.PerQuarter`, same as alphaTab), so triplets down to 1/32T are whole ticks.
- `DrumInstrument`: Crash1, Crash2, China, Splash, Ride, HiHat, HiHatPedal, Tom1–Tom4, FloorTom, Snare, Kick, Cowbell, Tambourine, Clap, Other.
- `Zone`: Default (head/bow), Rim, CrossStick, Bell, Edge. `Dynamic`: Normal, Ghost, Accent.
- `Articulation` (flags): Flam, Drag, Buzz, Open, HalfOpen, Choke, Closed (closed hi-hat = no Open flag; `Closed` forces the "+" close mark). `Sticking`: None, Right, Left.
- `InstrumentGroup` (lenient judging, statistics): Kick, Snare, HiHat, Toms, Crashes, Ride, Other.
- **Play order** (`PlayOrder.Build`): resolves repeats, voltas and D.C./D.S./Coda/Fine into `PlayedMeasure`s (written index,
  occurrence such as "bar 12, 2nd time", pass, start tick). After a jump, repeats are not taken again and only the final volta plays.
  A volta marked on its first bar only (Guitar Pro) reaches to the repeat end when the next volta follows that repeat end (#232);
  a repeat end without a start (e.g. cut off with the drumless intro) goes back to the first bar.
  Nested repeats are not supported.
- **Timeline** (`Song.Timeline()`): play order + `TempoMap` of the played timeline → every note with absolute tick and seconds.
  This is what playback and judging consume. `TempoMap.Scaled(f)` gives practice tempi.
- **JSON** (`SongSerializer`): camelCase, enums as strings, defaults omitted, versioned envelope (`schemaVersion`), validated on load.
- Technique exercises (BPM goal, pass rule, courses) are added in M7 (#52) on top of `Song`.

## Timing & clock model (accepted, ADR-0005)
- **Master clock = audio sample clock** of the ASIO output. Song time is `samplesPlayed / sampleRate`, mapped to musical time through the tempo map.
- **MIDI input** is timestamped on arrival with `Stopwatch` (QPC) in the MIDI callback; the APIs only offer whole-ms timestamps (spike #6).
  Each ASIO buffer callback records a QPC timestamp; a **continuously fitted, drift-corrected** linear model maps QPC onto the
  sample position (the UMC clock runs 143 ppm off QPC, spike #5). Hits are converted to song time with this mapping, not to "now".
- **Latency compensation** (#28): hits are moved back by the reported output latency (the player hears the click late), the MIDI input latency and a fine-tune; details in [MIDI](#midi-spike-6). The player's own rushing is never compensated silently.
  added to the expected note time, because the player hears the click late. Both are stored in the device profile
  (calibration wizard + manual fine-tune).
- Threads: ASIO callback thread (audio, never blocks) · MIDI thread (enqueue only) · judging worker (consumes hits,
  produces judgements into a lock-free queue) · UI thread (render loop reads snapshots at display rate).

## Notation (spike #4: accepted)
Implemented in `Drumpilot.Notation` (#11):
- `ScoreConverter` builds an alphaTab `Score` directly from the Core model: one percussion staff, neutral clef, **one voice
  with all stems up** (kick and hi-hat foot share the stems of simultaneous hand notes, drum-book style; #94), durations derived beat by beat from the onsets (a note lasts until
  the next onset, rests fill the beat; dotted values only on aligned positions), **automatic triplets** per beat, notes on the 1/64
  or 1/16-triplet grid kept where they are (others snapped into the grid their beat is written in, #80), repeats, voltas,
  sections, tempo marks and D.C./D.S./Coda/Fine directions. A reference map links every drawn note back to its Core note.
- `DrumKitLayout` defines staff line and notehead per instrument/zone (Weinberg/PAS by default) as our own articulation table.
- `NotationRenderer` returns RGBA tiles plus `NotationLayout` (notehead, beat and measure bounds) for overlays; no UI dependency.
  Hidden: title/artist (shown by our UI), track names, p/mf/f dynamics, the header tile and the "rendered by alphaTab" footer
  tile (alphaTab is credited in the app's credits instead).
- **Symbols** (#12): ghost (parentheses), flam (one slashed grace note), drag (two
  grace 16ths), buzz roll (alphaTab buzz tremolo "z"), rimshot (slashed notehead), cross-stick (circled x), ride bell (diamond),
  ride edge, half-open hi-hat (circle-slash), choked cymbal (staccato dot above the stem, Guitar Pro convention). Notes have no
  stored duration, so ties do not occur; tuplets other than triplets are not detected yet.
- **Drum engraving** (#93, [ADR-0007](decisions/ADR-0007-alphatab-drum-renderer.md)): `DrumScoreBarRenderer` subclasses alphaTab's internal
  standard-notation renderer (Krafs.Publicizer) and replaces its factory at startup: **horizontal beams** (each beam group at
  its outermost stem end, every stem from its own notehead), a plain **"3"** over triplets that are exactly one beam group
  (bracket otherwise), and `NoteLayout.StemEnd` (exact stem/beam end incl. a tuplet number or a choke dot) for the overlays. The
  converter forces **stems up** (`Beat.PreferredBeamDirection`); alphaTab's pitch rules would turn snare/tom stems down.
- **Own annotations** (#92): alphaTab draws only a fixed set of technique symbols above/below notes, so `AnnotationBuilder`
  derives annotations that the app draws on top of the tiles: **accents** right above their own stem end, one per chord
  (alphaTab would put them on the notehead side), hi-hat **"o"** on open hits and **"+"** where the hi-hat closes
  (the first closed hit or hi-hat foot after an open/half-open hit, or wherever `Articulation.Closed` is set), and **sticking**
  R/L per chord, placed **below** the staff (default, method-book style) or **above** the notes (setting). Rows stack outwards
  from the stem ends: accents, then sticking (above), then "o"/"+"; the staff geometry is fitted from the noteheads. alphaTab does
  not know about these rows, so `ScoreConverter` reserves them with invisible beat text (one line per row, never on a measure's
  first beat, which carries the section and tempo texts) and the renderer adds system padding below for the sticking row.
- **alphaTab is not thread-safe** (lazy static font metrics): every alphaTab call is serialised through one reentrant lock.
  `NotationRenderer.WarmUp()` runs at app start, so the first render is not delayed by JIT/font loading.
- App: `NotationView` renders in the background at device pixel density (sharp on high-DPI), debounced on resize, with zoom and
  measures per line.

**Import pipeline** (#32, `Drumpilot.Notation.Import`): `FileImport.Read(bytes, fileName)` picks the reader by extension (GP3–7, GPX,
MusicXML via alphaTab) and returns an `ImportedFile`: title, artist, tempo, bars, written duration, tracks (percussion or not,
channel, program, note count) with a proposed drum track (the percussion track with the most notes), sections with their bars,
the original bytes and their SHA-256. Errors are `ImportException`s with a readable message (unsupported, damaged, no tracks).
`ImportService` (App) reads off the UI thread, reports whether the file is already in the library (by hash) and stores the
reviewed song with the original file (`LibraryItems.OriginalFile`, `SourceFormat`, `SourceFileName`, `SourceHash`), so it can be
parsed again when the importers improve. Nothing is stored before the review (#38).

**Import review** (#38, `ImportPageViewModel`, mockup 07): opened with Ctrl+O / "Import file…" (or the dev tools' `import_open`), shown
in place of the current page with the library behind it (`MainWindowViewModel.IsImportOpen`). Every change (track, grid, a sound's
voice) converts the track again with the player's choices; rows keep their choice across conversions, and a sound only counts
as decided when the player chose it, chose it in an earlier review (#122: table `ImportChoices`, one voice or "ignore" per
sound key, saved on add / practise, never on discard; it beats the defaults), or a default (`GeneralMidiDrums.Substitute`) applies. Add and practise stay disabled while a
sound is undecided. The start bar proposes the first bar with drums; `Trim` cuts the song (sections shifted, jumps dropped,
the tempo in force kept) for the start bar and for the preview (a section, or 8 bars from the start).

**Export** (#80, `Notation/Export/SongExport`): the library's **Export…** menu saves the selected item, with its library title and
artist, through a save dialog. Only the drums. **Guitar Pro** (.gp, GP7) goes through `ScoreConverter` in export mode (accents on
the notes, sticking as the beat's text "R" / "L" / "RL"; on screen Drumpilot draws both itself) and alphaTab's `Gp7Exporter`;
the articulations carry Drumpilot's names ("HiHat Default Open"), which `DrumTrackConverter` reads back exactly, and a beat text
"R" or "L" becomes the sticking of the beat's hand notes. **MIDI** (.mid) is our own Standard MIDI File writer (format 0, 960
ticks per quarter): track name, tempo map, time signatures, sections as markers and one General MIDI note per hit on channel 10,
in the play order of the `Timeline` (repeats written out), velocities from `SongExport.Velocity` (shared with the playback);
flams, drags and buzz rolls are not written as extra notes, which MIDI could not tell from hits of their own. The MIDI import
rounds tempos to 0.01 BPM (whole microseconds per quarter). Round trips are tested. Of the 66 songs in the owner's library, all come back
from Guitar Pro note for note except one with flams on a 1/24 grid, which the notation snaps; from MIDI the same, except 64th
notes, which the MIDI import's finest grid (1/32) merges.

**MusicXML** (.musicxml, #177, `MusicXmlExport`) is our own writer (alphaTab only reads MusicXML): partwise 4.0, UTF-8 without a
byte-order mark, divisions = our ticks. One percussion part; every glyph of `DrumKitLayout` is a `score-instrument` (its name,
`midi-unpitched` = key + 1); notes are `unpitched` at the glyph's staff line (line 0 = F5) with its notehead, written with the
durations, rests and triplets of `ScoreConverter.Events` (tuplet brackets per beat); flams and drags as grace notes (flam slashed),
buzz as unmeasured tremolo, open / half-open / closed as `open` / `half-muted` / `stopped`, choke as staccato, sticking as words
below. Tempo marks are directions with `sound tempo` at their position, sections rehearsal marks, segno / coda directions; Fine and
the jumps are words plus a `<sound>` of their own (alphaTab reads only that). On import, `MusicXmlInstruments` gives alphaTab's
percussion articulations (one per instrument, in the order the notes first use them) their names from the file, so
`DrumTrackConverter` reads Drumpilot's own exports exactly; a note after on-beat grace notes (alphaTab gives unslashed graces
time) gets the time where its graces start; and a MusicXML D.S. / D.C. is "al Coda" / "al Fine" when the song has a To Coda / Fine.

**PDF and print** (#178, App `SheetExport`): `NotationRenderer` renders the song for the page's content width at 300 dpi (the screen
size with `Scale` = 300/96, `Print` = black bar numbers) and returns each system's bounds (`NotationLayout.Systems`). A system
with the space up to the next one is a band; pages take whole bands (the first page after a header with title and artist).
`SKDocument.CreatePdf` draws each page: alphaTab's tiles as images clipped to their bands, Drumpilot's own symbols (accents as
wedges, hi-hat "o" / "+", sticking) and the texts as vectors, the title and "n / N" at the foot. The same drawing gives PNG pages
for checks. Paper: `PaperSize.ForRegion` (Letter where the region is not metric, else A4). Print… writes the PDF to
`%TEMP%\Drumpilot\Print` and opens it with the default viewer (Avalonia's launcher). Vector notation would need alphaTab's SVG
output and an SVG renderer with its music font; the 300 dpi image prints sharply with fewer parts.

**Watch folders** (#121, `WatchFolderService`, table `WatchedFiles`): the folders (`AppSettings.WatchFolders`) are scanned at start and
watched with a `FileSystemWatcher` while the app runs (events debounced by 2 s; a file still being written is retried on its next
event). Only files directly in a folder with an importable extension count; a file is hashed only when its size or write time
changed. A hash already in the library links the file to that item (`Imported`); otherwise it waits for review (`ToReview`), as
*changed* when the same path was imported before. Files gone from the folders leave the table, their items stay. Any import or
update links waiting files at once (`LibraryService.Changed`). "Add all ready" (`ImportService.AddIfReadyAsync`) adds new files with
a drum track and no undecided sound (defaults and remembered choices) as songs from their first bar with drums; reading errors are
kept as `Error` with the message. "Update item" (`LibraryRepository.ReplaceImport`) replaces song and original file and keeps the
item's id and BPM goal, so the practice history (M8) stays attached; the review warns when the bar count changed.

**Drum track → Core model** (#36, `DrumTrackConverter`, `ImportedFile.ToSong(track, choices)`): every note's General MIDI key (GP3–GP5 and
GPX store it, GP7 and MusicXML refer to it through their articulation table; Drumpilot's own exports are read back by articulation
name) becomes a voice + zone + articulation (`GeneralMidiDrums`). Toms are assigned per file by pitch (two highest → Tom 1 / Tom 2,
floor toms → floor tom). Guitar Pro's ids beyond General MIDI (91 rimshot, 92 half-open hi-hat, 93 ride edge, 94–98 chokes, cowbell
and tambourine variants) are mapped too; GP7 chokes come from the articulation's staccato dot. Ghost / accent from the note, flam
(one grace) / drag (two) from grace notes, buzz from tremolo (hands only). The structure stays as written: time signatures, tempo
changes, repeats, voltas, segno / coda jumps, sections. Defaults for sounds without a voice (owner, 2026-11-01,
`GeneralMidiDrums.Substitute`): cabasa → open hi-hat in the main drum track (ignored elsewhere), bongos → toms (high → Tom 1, low →
floor tom), sticks → cross-stick; vibraslap, metronome and notes without a sound are ignored. They are reported as `AssignedSound`s,
so the review can show and change them. **MIDI files** (#35, `MidiFileReader` + `MidiImport`, alphaTab has no MIDI importer): every (track, channel) pair with notes is a
selectable track, channel 10 marks the drums; bars come from the time signature events, tempo changes and marker events (sections)
are kept. The chosen part's note-ons are quantized onto the bar grid (`QuantizeGrid`: Auto = the nearer of 1/32 and 1/16-triplet,
or a fixed grid the review offers via `ImportedFile.CanQuantize`), mapped like General MIDI drums with the same defaults
(`SoundResolver`), and get ghost (velocity < 50) or accent (≥ 115).
**PDF sheets** (#73, `Import/PdfImport` + `Import/Sheet`): PDFium (`PdfPages`, a small P/Invoke wrapper) renders each page to a
greyscale bitmap and gives its text with positions. Words are blanked out (titles and labels are not music); `StaffFinder` finds
five equally spaced long lines; `SheetReader` reads each staff in its band, every size in staff spaces: it clears the staff lines
where nothing crosses them, takes straight vertical lines as stems or bar lines (a line across the staff is a bar line unless a
notehead sits at one of its ends), finds the noteheads beside each stem (filled, x, circled x, diamond, ring; heads a third apart
are split, an x cut by a staff line is joined again, a head on the stem's other side only next to a regular one), counts beams and
flags at the beam end, and classifies what is left: rests (by the profile of their rows), augmentation dots, ghost-note brackets,
tuplet numbers (over a beamed group or under a bracket), accents, the hi-hat "o", repeat dots, one-bar repeats, clef and time
signature, and words drawn into the picture. `SheetSong` turns the bars into Core measures: onsets from the written durations voice
by voice (stems up / down), the time signature from the length of a bar where one is written, instruments from staff position and
notehead in the common drum key (`DrumKitLayout.Weinberg`). Each page is read at staff spaces of 14, 17 and 20 pixels and the
reading with the fewest bars that do not add up (then the most notes) is kept; `ImportedFile.MisreadBars` tells the review. The
round-trip tests draw songs with Drumpilot's own renderer (`SheetImages`) and read them back; the export test goes through a PDF.
MusicXML drums without MIDI numbers (notation programs) get their voice from the staff line
(`GeneralMidiDrums.FromStaffLine`: 3 = snare, 7 = kick …, #34). Anything else (congas, timbales …) is an `UnmappedSound`, left out until the review assigns
a voice or ignores it.

alphaTab (.NET build, rendering via AlphaSkia, MPL-2.0) is used for:
- importing GP3–7/GPX and MusicXML into its score model, then converting to the Core model (MIDI files: #35);
- rendering the Core model (converted back to an alphaTab score) into bitmaps and providing **note bounds**. Live feedback
  (coloured noteheads, cursor; the offset in ms is a tooltip) is drawn by us as overlays at 60 fps. Coloured noteheads come from extra
  renders with styled noteheads: the notehead rectangle of a judged note is copied over the normal tile, which keeps the exact
  glyph (#93 spike, [flat-beams findings](../spikes/flat-beams/FINDINGS.md)); see [spike findings](../spikes/alphatab-avalonia/FINDINGS.md);
- **Drum playback (#21):** `DrumMidi` builds a GM file from the `Timeline` (same repeats, jumps and tempos as the transport;
  keys from `DrumKitLayout`, velocity from the dynamic, grace notes for flams and drags). The synth gets the song only while the
  song's drums are heard from it (#206, `AudioService.LoadSynthDrums`): with a sample kit or a plug-in the kit track plays them and
  the synth stays idle. `DrumPlayback` renders it with alphaTab's
  streaming `AlphaSynthAudioExporter` on a feeder thread into a `SampleRing`; the audio thread only copies. The exporter starts
  at any tick, so every segment has a known song frame: on a seek, jump or new song the audio thread requests a segment (ahead by
  ≈ 170 ms while playing, at the stopped position otherwise, so Play starts at once; Play starting anywhere else counts as a jump,
  #185) and the feeder answers with the ring position
  where it starts. A spare exporter is prepared while the ring is full (creating one parses the SoundFont, ≈ 60 ms). Order
  that works: `LoadMidiFile` → `Setup` → `LoadSoundFont` → `LimitExport`. alphaSynth starts notes on 64-frame micro-buffers
  (≈ 1.3 ms), fine for reference playback; judging never uses synth timing.

The custom Skia renderer fallback is not needed (ADR-0002).

## Audio (spikes #5 and #7)
- `NAudio.Asio` 3.3 (MIT) `AsioDevice` for ASIO output, using COM interop with no ASIO SDK headers. **All ASIO calls on an STA thread.**
- Default buffer 128 frames; recommended 48 kHz (192 kHz brings no benefit).
- **Windows audio (WASAPI, #107):** `NAudio.Wasapi` 3.3 `WasapiPlayer` in shared mode, listed as "WASAPI: Windows default" and
  "WASAPI: <device>" before the ASIO drivers. With no output chosen the Windows default plays, so nothing needs setting up
  (owner: how it is set up is up to the user). It runs at the device's mix-format rate; the buffer setting becomes the stream
  latency (≥ 10 ms). "Windows default" uses automatic stream routing (follows default-device changes); a chosen device uses
  IAudioClient3 low latency instead (NAudio cannot combine them; `BuildAsync` is needed for routing). WASAPI wants a
  multithreaded apartment, so its calls are passed from the ASIO STA thread to the thread pool and awaited there. Measured:
  callbacks start at once (no 2.8 s start-up as with ASIO4ALL), ≈ 10 ms reported latency.
- `AudioOutput` (`IAudioOutput`, #18, #107) owns one STA thread with a work queue; every driver call (probe, prepare, test tone) runs there and
  callers await the result. A driver is only opened when the user picks it in Settings → Audio (opening ASIO4ALL takes the Windows
  sound devices for a moment). Opening with a sample rate the driver supports switches the driver to it; the reported output latency
  (`OutputLatencySamples`) is shown and later feeds latency compensation (#28).
- **Engine (#19):** `AudioEngine` is the device's `ISampleProvider`. Each callback records `(QPC, stream frame)` in `AudioClock`,
  renders the `Mixer` at the `Transport`'s song position and advances the stream. It measures itself (#206, `RenderStats`): per block
  the render time against the buffer's budget (overruns), callbacks later than 1.5 buffers, and what the audio thread allocated; each
  `MixerChannel` its own render time and allocations. `AudioService` resets them when a play starts and adds the process's GC
  collections, pause time, allocations and settings reads since (dev MCP `get_audio_state` → `performance`). `AudioOutput.StartEngineAsync` hosts it on the
  ASIO thread. Probing, checking or the test tone stop it (`EngineStopped`), and so do driver faults and driver resets. With the
  kit heard through Drumpilot, `AudioService` starts it again 0.4 s later with the saved output (#198; quick successive stops start
  it once; after five restarts in a row that each ended within 3 s it waits for the next play).
  What runs at every hit or frame while playing must cost the same at the end of a long song as at its start (#225): the judged
  heads are kept up to date by the feedback (not copied per hit), the notation draws its overlays only around its viewport, and the
  synth feeders copy each rendered chunk into one reused buffer.
  #226: the notation's overlays are retained visuals of their own (`SymbolLayer`, and one `FeedbackPatch` per bar under it): the
  compositor keeps a visual's draw list until that visual is invalidated, so a hit re-records one bar, not the page. Avoid objects
  with finalizers per render (each `DrawImage` / `DrawGlyphRun` holds a finalizable `Ref<T>`; `FormattedText.Draw` shapes again
  every time): they keep young garbage alive into gen 1. Streams from the driver thread (the hi-hat pedal) reach the UI thread
  through `LatestOnUi<T>`: one post at a time, with the latest value.
  Heavy work that a song's end brings waits for silence (#227): `AudioEngine.QuietFor` is how long the output has stayed below
  `QuietPeak` (≈ −48 dBFS); `PlayPageViewModel` builds the summary and stores the run only once it has been quiet for 150 ms (at
  most 2.5 s, `AudioService.WhenQuietAsync`), and `FlushSummary` shows a waiting summary at once before a new run, another song
  or a score reset. A GC pause in silence is not heard; `RenderStats` marks each glitch `Audible` or not.
  - `AudioClock`: callbacks are averaged in 5 ms bins, and a least-squares line over the last ≈ 5 s of bins is the QPC ↔ stream
    frame mapping. Tests cover 143 ppm drift and burst jitter. The mapping refers to the frame being *written*; add the output
    latency to get the moment it is heard.
  - `Transport`: play / stop / seek (in frames or ticks; negative = count-in). A new tempo map keeps the musical position. The
    state is one immutable `TransportState` anchored at the next stream frame, so the audio thread reads it without locks.
    `AudioEngine.SongSecondsAt(qpc)` / `SongTicksAt(qpc)` convert MIDI timestamps (#27).
  - `Mixer`: channels (volume, mute) of `IMixerSource`s, master volume and a hard clip; the channel list is copy-on-write.
    `SampleRing` + `RingSource` serve sources that are rendered ahead on a feeder thread (synth #21, backing track #62).
  - Measured with ASIO4ALL (48 kHz / 128): the first callbacks arrive ≈ 2.8 s after `Start()`, then steadily 375 buffers/s, and
    the drift estimate settles near 0 ppm within ≈ 2 s. The engine is therefore started ahead of playback, not on Play.
- **Kit pass-through (#75):** `KitSounds.FromSoundFont` renders every General MIDI key of the kit layout once at velocities 40, 80
  and 127 (one MIDI file, a strike every 4 s, alphaTab's exporter; silent tails trimmed) in the background when the engine runs with
  the setting on. `KitSampler` (mixer channel "Kit", ignores solo) gets hits from the MIDI thread through a lock-free queue and
  starts a one-shot at the hit's stream frame (`AudioClock.FrameAt(timestamp)`) plus one buffer, so hits keep their spacing; the
  softest layer at least as loud as the velocity plays, scaled down; the velocity is the module's own (`KitEvent.Raw`: the profile
  only says which drum the note is, its learned range is for judging and step input). Stops fade a key out over 10 ms: a closed
  hi-hat or the pedal closing stops the open hi-hat, a cymbal grab its cymbal. `AudioService.PlayKit` maps the pad to the key as the
  drum playback does (`DrumKitLayout.Weinberg`).
- **Sample kits (#86):** `SfzKit.Load` reads the SFZ subset drum kits use (headers with inherited opcodes, `#define` (several
  per line; at each `$` the longest defined name), `#include` (paths from the main file's folder), note names, `sample` /
  `default_path`, key and velocity ranges, `seq_position` / `lorand` round robin, the volumes of all headers, `amplitude`, `pan`,
  `tune` / `transpose`, `offset`) as the kit sounds when loaded: controllers at their `set_cc` / `set_hdcc` values decide `locc` /
  `hicc` conditions (a microphone switched off, a hi-hat pedal range) and scale `amplitude_onccN` / `pan_onccN` (a microphone's fader),
  only the `sw_default` keyswitch's `sw_last` regions count; release triggers, `sw_down`, `on_loccN` and `*silence` regions are left
  out for the keys Drumpilot plays: regions that fire together (microphones) are mixed, round-robin positions become variants
  (at most 4 per strength), samples are decoded (WAV, or MediaFoundation for FLAC / OGG), made stereo and resampled, and cut to 2.5 s
  (cymbals 5 s). `KitSounds` then plays with the SFZ velocity curve ((v/127)²). `VoicePool` is the voice engine shared by `KitSampler`
  (the hits) and `KitTrack`, which plays the song's drums (`DrumMidi.Hits` at their song frames; seeks and loops reposition, the
  count-in stays silent) on the "Drums" channel in place of the synth while a kit is chosen. A kit that cannot be loaded sets
  `AudioService.KitError` and the SoundFont takes over. `KitPath` null means the built-in kit (`Kits/NakedDrums`, Windows only),
  `DrumPlaybackSettings.SoundFontSounds` the synth; keys a kit lacks are rendered from the SoundFont at velocity 127
  (`AudioService.WithSoundFont`). The built-in kit is made with `tools/KitCurator` from Naked Drums' General MIDI preset: mixed per
  strike by `SfzKit`, tails shortened and faded, one master gain (loudest peak −1 dBFS, hi-hats and ride trimmed up), written as
  16-bit 44.1 kHz FLAC with Windows' encoder (8.4 MB, small enough for plain git like the SoundFont).
- **VST3 instruments (#110):** `native/vsthost` is a small C++ host on the VST 3 SDK's hosting classes (`Module`, `PlugProvider`,
  `HostProcessData`, `EventList`; SDK 3.8.1, MIT) with a C API (`vh_load`, `vh_note`, `vh_pressure`, `vh_process`, `vh_get_state` /
  `vh_set_state`, `vh_editor_show`, `vh_unload`), built by `native/vsthost/build.ps1` (CMake + MSVC, static C runtime) and checked
  in as `src/Drumpilot.Audio/Native/vsthost.dll`. `VstPlugin` wraps it: every plug-in is created, saved, restored and shows its
  editor (a top-level window) on one STA thread that pumps Windows messages (spike #188: Superior Drummer 3 stays silent without a
  message loop on its creating thread); loading never blocks the UI. Instances (a big drum plug-in holds ≈ 1 GB) live in two slots
  (`AudioService.Kit.cs`, #200): the song's and the kit's own; with the same plug-in for both and no second instance chosen
  (`DrumPlaybackSettings.SharesPlugin`) the song's serves both roles: `KitSampler` and `KitTrack` drive an `IKitVoices`, the sample `VoicePool` or `VstVoices`, which queues MIDI messages at their
  stream frame. The player's hits reach it raw (`AudioService.PlayKitMidi` from `MidiService.MessageReceived`: notes with their
  velocity, note-offs, controllers through the plug-in's `IMidiMapping`, poly pressure), so it plays as standalone with the module's
  map; the song's strikes go on the module's notes (`ModuleNote`, from the kit's mapping profile; the General MIDI key if it has
  none), with the pedal controller's position before each hi-hat (`PedalValue`) and a note-off 200 ms later. Then
  `VstInstrument` renders the queue on its own mixer channel, "Drum plug-in" (the song's) and "Kit plug-in" (the kit's own), placed last
  (`AudioService.PlaceVstChannels`) so they render what the strips before them queued for the same block. A muted strip is not
  mixed, so its notes are not sent; the instrument channel's volume is its strip's (#200: the song's the Drums volume, the kit's the
  Kit volume, a shared one the Kit volume, to which the Drums volume is then linked in the settings and the mixer). `KitPath` (the
  song's drums) and `KitChoice()` (the kit: `KitSoundsPath` with `KitOwnSounds`, else `KitPath`) ending in .vst3 select it; sample
  kits load once per source and rate and are shared when both use the same. The state is saved per plug-in path
  (`DrumPlaybackSettings.VstStates`, base64; the kit's second instance under `KitStateKey`) when its window closes and restored on
  load. A plug-in that fails to load sets `KitError` and the sounds take over.
- **Band (#62):** `Notation.Import.Arrangement` reads the stored original file again (alphaTab score or our MIDI reader) and keeps the
  notes of every non-percussion track per bar of the file; `ToMidi` lays each written bar's notes wherever the timeline plays it
  (a note is cut where a jump follows), from the file's bar `FirstBarOf(song)` (= file bars − song bars: the import drops leading
  bars without drums). A second `DrumPlayback` (`LoadMidi`) renders it on the "Band" channel; mute / solo per instrument rebuild
  the MIDI and the synth goes on at the current position.
- **Backing track (#63):** `BackingTrack` decodes the file with MediaFoundation (NAudio.Wasapi) to stereo floats at the engine rate
  (`WdlResamplingSampleProvider`); `Mix` reads the audio frame *song frame + offset*, so seeks, loops and the count-in follow the
  transport. Files are stored under `media/backing/` (SHA-256 names); `LibraryItems.BackingFile`, `BackingName`, `BackingOffsetMs`.
- **Time-stretch (#65):** at a practice tempo k ≠ 1 `AudioService` has `BackingTrack.Stretch(k)` make a copy with SoundTouch in the
  background (short windows 20 / 8 / 4 ms and ≈ 14 ms × (1/k − 1) of leading silence, measured, keep the beats within ≈ ±15 ms) and
  swaps it in with `Use`; song frame f then plays frame f + offset / k of the copy. The last three tempi are cached. #190: the file is
  cut into up to 8 segments (≥ 10 s each) stretched in parallel: each starts 1 s early (that output dropped, so SoundTouch has
  settled and needs no lead correction) and runs 20 ms past its end, crossfaded into the next; each lands at its start / k. Measured
  on a 4-minute song against one pass: same length, beats within SoundTouch's own jitter (mean ≤ 0.2 ms), 5.9 → 1.7 s at 50 %, 4.1 →
  1.1 s at 75 %, 3.7 → 1.05 s at 90 % on 8 cores. The drumless copy is stretched at the same time, and only when the drum level,
  drums-only or the recording's drums channel needs it. A backing track not heard (muted, volume 0, another channel soloed: the
  mixer's own rule) is not stretched and not waited for at the start; `UpdateBacking` / `ResumeStretch` stretch it once it is heard.
  `BackingProgress` (whole percents) shows as a bar under the tempo, a line above the notation and "preparing n %" on the
  mixer's backing strip; `get_audio_state` reports `Stretching` / `StretchProgress`.
- **Getting ready to play (#234):** `AudioService.PrepareAsync` / `PlayAsync` first wait (`ReadyAsync`, AudioService.Prepare.cs) for
  what the song needs and is heard: output → clicks → library lookup (`SongComing`) → decode → stretch → plug-in → sample kit.
  `IsPreparing` and `PreparationStep` say which; `PreparationViewModel` / `PreparationCard` show it after 150 ms over the play view's
  notes, and over the page elsewhere. `SkipPreparing` starts with what is ready (not without output and clicks), `Stop` or another
  play cancels. The play view prepares before its run begins, so waiting is not part of the run's time and a cancel leaves a paused
  run paused. `PlayAsync` returns whether the song was played to its end; an output that ends in the middle does not count as one.
  `get_audio_state` reports `Preparing`.
- **Drum removal (#68, ADR-0008):** `Drumpilot.Audio.Stems`. `IDrumSeparator` takes stereo at 44.1 kHz and gives it back without
  drums. `SpleeterSeparator` runs the four bundled Spleeter networks (ONNX Runtime) one 512-frame block at a time around our own
  STFT (4096 / hop 1024, periodic Hann, 3072 zeros in front), Wiener-like masks (squares over their sum; above 1024 bins the frame's
  mean) and weighted overlap-add. `DemucsSeparator` runs a user-supplied HTDemucs ONNX (input `mix` 1×2×343980, output `stems`
  row 0 = drums) in 7.8 s segments with linear fades (none before the first or after the last); High = 50 % overlap and a second
  pass a quarter second later, averaged. Drumless = the mix less the drums. `Drumless.Create` decodes the recording to 44.1 kHz,
  separates and writes `<name>.nodrums.<model>.wav` (16-bit, through a `.part` file) next to it; `Drumless.Best` picks the best
  model there is (`demucs-hq` > `demucs` > `spleeter`). The Spleeter files are fetched at build time by
  `Stems/SpleeterModels.targets` (pinned URLs, SHA-256 checked, cached in `obj/models`) and copied to `Models/Spleeter`.
  `OnnxModel` is the only code that opens and runs models (a test guards it): it turns the trace events of ONNX Runtime off before
  every load and run (#237), since a trace session starting in Windows turns them on again. PRIVACY.md describes this.
- **Own drumless file (#169):** `Drumless.AttachOwn` keeps the user's file next to the recording (`<name>.nodrums.own.source.<ext>` plus
  `.json` with its name and offset); `DrumlessAlignment.Find` lines it up with the recording by cross-correlating the waveforms at
  ≈ 2 kHz over ±60 s (FFT; loudness envelopes follow the drums and matched half a beat off), refines at 44.1 kHz and compares the
  first and last third for drift; `Drumless.SaveOwn` writes `<name>.nodrums.own.wav` shifted and cut to the recording, so it plays
  like the models' results and ranks first (`own` > `demucs-hq` > `demucs` > `spleeter`). `DrumlessAlignPageViewModel` is the page.
- **Drum level (#157):** `BackingTrack.Decode(path, rate, drumlessPath)` decodes the recording and its drumless version both to
  44.1 kHz and resamples them the same way, so they stay sample-aligned; `Mix` plays `level × recording + (1 − level) × drumless`
  (`DrumLevel`: 1 / 0.5 / 0 for the editor's switch, #158), and `StretchDrumless` stretches the drumless copy with the recording (#65).
  #166: in the song's mix the track plays the recording without its drums (`DrumLevel` 0) and `BackingTrack.DrumsPart`, a second
  source in step with it (offset, stretched copy, silence), the recording less its drumless version on a mixer channel of its own
  ("Rec. drums": volume `SongMix.BackingDrums`, null = 0, mute `BackingDrumsMuted`, solo for the session).
  `DrumRemovalService` runs one removal at a time with progress and cancel; the model comes from `AppSettings.DrumRemoval`.
- **Drumless intro (#142):** the bars an import left out are read again from `LibraryItems.OriginalFile` (any track, notes dropped,
  `ImportService.Trim(full, 0, n)`) and kept as song JSON in `LibraryItems.BackingIntro`; `SongIntro.Prepend` puts them before the
  stored song when the play view or the alignment opens it (the song's tempo returns at its first bar). The arrangement's first bar
  (`SourceBars − song bars`) is then 0. The stored song itself never changes.
- **Mixer (#66):** a library song's mix (`SongMix`: click, drums, band, backing as volume + mute, instruments by track index) is JSON in
  `LibraryItems.Mix`. While the play view shows the song, `AudioService.UseMix` makes the channels follow it instead of the
  settings; an instrument's volume scales its channel volume (CC 7) in the band's MIDI. `MixChanged` → saved after 400 ms.
- **Alignment (#64):** pinned bars (`BackingAnchor(Bar, AudioMs)`, played bars, JSON in `LibraryItems.BackingAnchors`) give
  `BackingAlignment.Of` an offset (the first pin) and, with two or more, a `TempoMap` whose tempo between two pins is scaled so the
  bars take as long as in the recording; before the first and after the last pin the song plays at the relative speed
  (`LibraryItems.BackingSpeed`, #139; null = 100 %). The play view sets it as
  `Song.PlayedTempo`, so `Timeline`, click, drums, band and judging follow the recording; the backing track itself plays linearly.
- **Suggested pins (#180):** `AlignmentAnalysis.Suggest` (Audio) turns the recording's drums (`BackingTrack.Drums()`: the recording
  less its drumless version) into an onset envelope (5 ms steps), finds the start candidates (the six best places for the first 32 bars with hits and, #228, the six best for the whole song,
  anywhere in the recording), follows every bar's kick, snare and tom hits from each with a Viterbi path over the lags (±3 s, a cost per
  change of lag, so a bar caught on a neighbouring sixteenth does not pay) and keeps the path that fits best. Runs of equal lag are the steady stretches; the pins go
  to the first bar and both ends of every drift (the downbeat after the last steady bar, the bar after the first steady one),
  and `Refine` adds a pin wherever a bar between two pins is further than the tolerance (`AppSettings.AutoAlignToleranceMs`, 20 ms) off their even stretch. The drumless intro (`LibraryItems.BackingIntro`, the
  column keeps its name) belongs to the item, not to its backing track.
- Internal mixer bus: metronome · synth (alphaSynth via a custom `ISynthOutput` ring buffer fed by a feeder thread; the ASIO callback only copies, spike #7) · backing track (decoded with NAudio/MediaFoundation, time-stretched
  with SoundTouch) · later hit pass-through.
- **Metronome (#20):** `MetronomeTrack` turns the played bars (each with its time signature) plus 0–2 count-in bars at negative
  ticks into clicks (accent, beat, subdivision, spoken number). `MetronomeSource` starts each click on the exact frame of its tick on
  the transport's tempo map (tested to the sample) and keeps up to 16 voices ringing across buffers. Sounds are synthesized in
  code (click, woodblock, cowbell, hi-hat), loaded from the user's WAV files, or spoken by the Windows speech synthesizer
  (`System.Speech`, generated on the PC, trimmed so each word starts on its beat). `AudioService` (App) keeps the engine running,
  puts the metronome on the mixer, counts in and stops at the end.

## MIDI (spike #6)
- **NAudio.WinMM** 3.3 (`MidiIn`) behind an `IMidiInput` interface (WinRT or Windows MIDI Services can be added later).
- Ports: WinMM input ports are **exclusive**. With a MIDI splitter (owner's setup: Beatlii + Superior Drummer in parallel) Drumpilot
  reads a **virtual port**. WinMM cannot tell a device port from a virtual one, so Settings → MIDI & Mapping always explains this
  under the device list instead of warning about a particular port (#24).
- `MidiService` (App) owns the `IMidiInput`, saves the chosen port in the settings (`midi.port`) and opens it only after the user
  chose it (never grabs a port unasked). A saved port that is missing stays listed as "(not connected)"; ⟳ looks again and reopens it.
  Busy ports (`MMSYSERR_ALLOCATED`) and missing ports get their own message. Every message is stamped with QPC in the driver
  callback and raised on the driver thread; the hit monitor posts the shown kinds (note-on, aftertouch, CC) to the UI thread.
- Message handling: note-on with velocity 0 = note-off; **poly aftertouch = cymbal choke**; CC 4 = hi-hat pedal; MIDI clock (`F8`)
  and reset controllers (CC 121/123) are ignored.
- **Mapping profile** (#25, simplified in #118, `MappingProfile` in Drumpilot.Midi): one row per **voice of the editor** plus the
  three zones the notation distinguishes (snare rimshot, cross-stick, ride bell) = `StandardPads`, 12 rows; optional voices (Crash 2,
  Tom 3/4, China, Splash, auxiliaries, `OptionalPads`) show when they have notes (#119). Each row takes any number of notes (all
  zones of a pad; cymbal edges count as the bow, tom rims as the tom). Open / closed hi-hat comes from the pedal; the hi-hat row's
  `OpenNotes` (GM 46 / 26, or learned with the pedal open) decide only before the pedal sent anything. Older profiles with a row per
  zone are merged on reading (`Simplified`, JSON schema 2). The optional voices of the kit (#119, `KitVoicesViewModel`, saved as
  `AppSettings.KitVoices`) are one list for the editor (`StepGrid.RowsFor(song, kitVoices)`) and the mapping; judging needs nothing
  extra: lenient matching prefers the exact voice and otherwise takes the group. Each row has its MIDI notes and the velocity range of the player's soft and hard hits, which is
  stretched to 1–127 so dynamics compare across pads. A note belongs to one pad only (assigning it elsewhere moves it). Plus the
  hi-hat pedal controller (CC 4) and its threshold (below = open). `MappingProfile.GeneralMidi` is built in and read-only; editing
  it stores a copy "<input> (custom)". Versioned JSON (`MappingProfileJson`, schema 2) for export/import and the database.
- **Presets** (#76, `MappingPresets`): built-in profiles for drum modules on the editor's voices (rims and edges count as the pad,
  toms 3 and 4 as the floor tom, the first two crashes, china and splash as the crash, the foot splash as the hi-hat foot; aux pads
  and choke notes are left out), each with the modules it covers: Roland V-Drums (TD-07, TD-17, TD-27, TD-50, TD-50X, V71), Alesis
  (Nitro/Surge, Crimson Mesh Kit, Crimson II), Yamaha (DTX4, DTX5), EFNOTE 3/5/7 and 2box DrumIt Five MKII; and Superior Drummer 3's default map (#230), for a kit set to
  it: every articulation counts as its drum, racktom 3 as tom 2 as in General MIDI, cymbals 1–5 as the crash, mute hits and brush
  swirls left out, and each voice's first note is the main articulation the song's drums are sent to the plug-in on.
  "New from preset" in the profile's menu stores an editable copy for the input; the status says it is untested on the module.
  Each preset follows the maker's published note chart, named in `MappingPresets` (#216: Roland's note map pages, the Alesis user
  guides and support FAQs, the Yamaha MIDI references, the EFNOTE reference guide, the 2box manual; #230: Toontrack's MIDI Mapping Layout, printed from the plug-in); a module without a published chart gets
  no preset (the Alesis Strike and Yamaha's DTX-PRO / DTX-PROX were dropped for that). The app does not show where a preset comes from.
- Storage: table `MappingProfiles` (name + JSON) and `DeviceProfiles` (MIDI input name → mapping profile, null = GM; later the
  latency offset, #28). Disconnect (#120) closes the input and stores that, so neither Refresh, the play view nor the next start reopens it until Connect.
  `MidiService` loads the profile of the input when it opens; `IMappingStore` (`DbMappingStore` on a
  background thread after the library's migration).
- `KitInput` reads messages through the profile into `KitEvent`s: note-on → hit (pad or null = unmapped, normalised velocity,
  hi-hat open/closed), poly aftertouch → choke of the note's pad, pedal CC → pedal position. Hi-hat openness: once the pedal
  sent a value it decides (value below the threshold = open), before that the note does. Note-offs, clock, CC 121/123 and other
  controllers give nothing. Judging (#27) consumes these events.
- **Latency compensation** (#28, owner decision: hardware by default, the player's own offset is never hidden silently): hit song time =
  `SongSecondsAt(arrival QPC)` − reported output latency (what the player heard) − MIDI input latency (per input in
  `DeviceProfiles`, default estimate 3 ms) + fine-tune (per input, −50 … +50 ms) = `AudioService.HitMs`. The optional play-along
  test (`LatencyCalibration`: 16 clicks at 90 BPM, 4 counted in) measures the raw mean offset and shows it split into the
  estimated hardware part and the rest (the player); "Apply all" moves the player's part into the fine-tune.
- **Live feedback** (#29, `LiveFeedbackViewModel`): while the play view plays, each kit hit is timed on the driver thread (`HitMs`) and
  judged on the UI thread by a `JudgingEngine` over the notes from the start bar at the practice tempo (restarted on a jump or a
  tempo change); every frame `Advance` (30 ms behind the hit clock, so a hit on its way still counts) calls passed notes missed.
  Hits more than "missed beyond" before the start bar (the count-in) are ignored. Each judgement keeps its `TimedNote`
  (`ExpectedNote.Source`), so the page knows the drawn note. `NotationView` renders the page once more per rating colour with
  coloured noteheads (`NotationOptions.HeadColor`, after the normal page) and copies a judged head's rectangle from that layer:
  the exact glyph, no re-render per hit. An early head gets a ◀ before it, a late one a ▶ after it (#87), drawn over the page;
  a note missed by a hit too far off (`OffTimeHeads`, from `JudgementReason.TooFar`) gets the same arrow in the Early or Late
  colour (#213), live and in the summary's worst bars.
  The layer colours come from `FeedbackPalette` (`UsesFeedbackPalette`), which re-renders the layers when the palette changes. The strength of each hit (#162): `LiveFeedbackViewModel.Strokes` keeps the last 256 hits as played (tick, pad, velocity, rating, and when it was judged); the play view's `StrengthLane` overlay draws a thin bar per staff line for the latest hit of the row being played, right of the row (page mode) or at the view's right edge (scroll mode), as long as the velocity (28 px at 127) and in the rating's colour; it falls back like a VU meter (#204, `StrengthLane.LengthAfter`: 28 px per
  `FallTime` = 1.5 s, from the judging time). Hits while nothing is judged (#205: stopped, paused, count-in) are kept as
  `LiveFeedbackViewModel.FreeHits` and drawn on the current row at their pad's line in the accent colour (grey without a mapping), and the view redraws the lane every frame while a bar is still falling. Wrong hits are grey heads at their time (cursor mapping) on their instrument's staff
  step (`MeasureLayout.StaffY`). Hovering a judged note shows rating, offset, instrument and position.
- **Run summary** (#30, `RunSummaryViewModel`): `LiveFeedbackViewModel` keeps a `JudgingTally` per run (play → stop) besides the
  counters. When a run with at least one hit ends (played to the end or stopped with Space; Home and leaving abandon it), the play
  view shows the summary on top: accuracy, timing score, mean offset / SD, counts, a 5 ms histogram, `JudgingTally.Groups` per
  instrument group, and "today on this item" (runs of the day per title, kept in memory while the app runs; every stored run counts, also one left with Esc).
- **Step input from the kit** (#84, `EditorPageViewModel.KitInput.cs`): with the Kit button (Ctrl+Shift+K) on, a hit sets its pad's note at
  the editor cursor (`MappedPad` zone and articulation, `PadMapping.DynamicOf`: ghost below 40, accent from 105 on the normalized
  velocity) and moves the cursor on; hits within 50 ms of a step's first hit (QPC timestamps) are a chord. A `SongEditor` stroke per
  step makes it one undo step, including a bar added past the end. Ignored while playing or when the editor is not on screen.
- **Recording from the kit** (#72, `EditorPageViewModel.Record.cs`, `Core.Editing.KitTake`): Record (Ctrl+R) plays
  `KitTake.ForPlayback(song, replace, 64)` (Replace: the notes removed; both: 64 empty bars appended) through `SongToPlay` (#158 intro)
  from the cursor bar with the metronome forced on and at least one count-in bar. On the MIDI driver thread a hit is stamped with
  `AudioService.HitTick` (`HitMs` — output latency, input latency, fine tune, as judging — on the transport's tempo map), then collected
  on the UI thread with its mapped note. At Stop (or the end) `KitTake.Apply(song, hits, fromTick, untilTick, resolution, triplets,
  replace)` places every hit in its played bar (the `Timeline`, repeats resolved; ticks past `TotalTicks` are bars appended after the
  last written bar) and beat (a hit up to half a step early belongs to the next beat), chooses per beat the straight or triplet step
  (`StepGrid.StepTicks`) whose summed timing error is below half the other's, snaps, keeps the loudest hit per instrument and step,
  removes (Replace) the notes in [fromTick, untilTick) of every passed bar, and writes the notes; `SongEditor.Replace` makes it one
  undo step. Hits more than half a step before the start (the count-in) are left out.
- Learn wizard (#26, #118, `MappingLearner`): steps through the rows ("hit every zone you want counted here, softly and hard, then
  Next"): a step collects hits until Next (Enter / Space; Next without hits skips); their notes go to the row (taken from other rows),
  their velocities become its range (kept at 1–127 if they are less than 30 apart). Hi-hat notes heard only with the pedal open
  become its open notes. A note learned for one row in the session is not taken by a later one (e.g. a rim that sends the head note). Pedal step: the controller that moved most, threshold in the middle of its range. Every step is saved at once.

## Data (SQLite)
Location: `%LOCALAPPDATA%\Drumpilot\drumpilot.db` (+ `media/` for large files such as backing audio). `Data.DataFolder` (#218) finds
the folder for the app: the folder and database of the name before 0.1.15 move there once at the first start, the journal (`-wal`)
with the database and the `-shm` index deleted. #223: only while no other program has a database file open; otherwise nothing is
changed or copied, the app uses the old folder and file for that run (`DataLocation`) and moves them at a later start. The MCP
server only looks them up (`DataFolder.Find`) and never moves them; backups take the database under either name, and backups from
before still restore. #222: `AppPaths` resolves this on first use only, and every test assembly points `DRUMPILOT_DATA_DIR` at a
temporary folder, so no test reaches the real profile. The migration `RenameToDrumpilot` renames the built-in book's key and the
artist of the app's own songs, and the starter content version 5 brings the book's new title and texts.

| Table | Content |
|---|---|
| `LibraryItems` | id, type (Technique/Song), title, artist, tags, original file (blob), source format, parsed Core model (JSON), BPM goal, original tempo, pass rule (runs, accuracy, missed; #52), own strictness (#52), best Perform grade (#40), best clean tempo (#53), source song and bars of an exported exercise (#55), bundled (an exercise of a book, Courses page only; #56) and its book key (#143), backing track file, name and offset (#63), created/updated |
| `Courses`, `CourseItems` | courses (#54): name, description (#56), book (#143; null = the user's own), created; their exercises: library item, position in the path, unlocked by hand ("Unlock anyway"); deleting a course or a library item removes its rows in `CourseItems` |
| `Books` | books of courses (#143): key (the id from the file; a book of the same key is updated), name, version, description, author, built-in (the starter book: never removed), added. Removing a book removes its courses; its exercises stay (found again by `LibraryItems.BookKey` when the book comes back). `LibraryService.InstallBookAsync` adds or updates a book in one change: exercises matched by title within the book get the new notes and goal and keep their progress, courses matched by name keep their "unlock anyway" steps, courses the new version lacks go. File format: [book-format.md](book-format.md) |
| `Sessions` | one row per practice **day** (local date): total practice time (#57) |
| `Runs` | session, item (null when not in the library or deleted), title, start/end, mode (Practice, Perform, Wait), tempo, difficulty preset, strictness, start bar, completed, settings snapshot (JSON: windows, loop, tempo trainer, gap click, metronome), summary metrics (counts, accuracy, score, mean offset, SD), Perform grade (#57; one play→stop, a loop until stopped) |
| `Hits` | run, rating and reason, tick and written bar, notated instrument (null for a wrong hit), played pad and zone, MIDI note, velocity, hi-hat open (the pedal as decided at the hit), song time, signed offset (#57) |
| `CleanTempos` | library item, BPM, when: each new best clean tempo (#60; the migration starts each item's history with its best so far) |
| `DeviceProfiles` | ASIO/MIDI devices, latency offsets, mapping profile ref |
| `MappingProfiles` | note → instrument/zone mappings |
| `Goals` | practice goals (#61): kind (daily / weekly minutes, an item's tempo, an instrument group's timing), target, item or group |
| `Settings` | app settings (today a JSON file, `SettingsStore`) |

EF Core migrations version the schema.

Implemented so far (#16): `Drumpilot.Data` with `DrumpilotDb` (EF Core 10, SQLite) and the `LibraryItems` table; the app
creates or migrates the database at start (`DrumpilotDb.Migrate`, folder from `AppPaths`, so `DRUMPILOT_DATA_DIR` also
moves the database). `LibraryRepository` adds, updates, loads, lists and deletes items; the song is stored as
`SongSerializer` JSON, title/artist/tags are copied into columns for the list. Times are stored as UTC ticks (SQLite cannot sort
`DateTimeOffset`). New migration: `dotnet tool run dotnet-ef migrations add <Name> --project src/Drumpilot.Data` (the tool
is pinned in `dotnet-tools.json`, `dotnet tool restore` installs it); migrations are generated code and skipped by the analyzers.

Backup (#88, `BackupArchive`): a zip of a SQLite online-backup snapshot of the database, `settings.json`, `media/` and `manifest.json`
(format, app version, schema = last applied migration). A restore is checked (format, a schema this version knows), staged as
`restore-pending.zip` in the data folder and applied when nothing else writes: in the app's exit handler before it starts again, or at
the next start before anything opens the database or settings. Replaced files are kept as `*.before-restore`; `DrumpilotDb.Migrate`
then brings an older schema up to date.

History (#57): `HistoryRepository` stores a run (`RunRecord`: metrics from the run's `JudgingTally`, one `HitRecord` per judgement with its
place in the song from `LiveFeedbackViewModel.RunPlaces`) in one transaction on the session of its local day, and answers the
library's per-item practice (`ItemPractice`: runs, days, last practised, last accuracy), the runs of an item and a run's hits.
`HistoryRepository.ClearItem` (#210) removes an item's runs, hits and clean tempos and resets its bests in one transaction; the
sessions keep their practice seconds. The library and the Courses page call it through `HistoryClearing`, which asks first.

## UI (App)
- Avalonia 12 + CommunityToolkit.Mvvm; views: Library, Courses, Editor, Play (Page/Scroll), Run Summary, Statistics, Settings.
- Shell (#10): `MainWindow` with sidebar navigation; pages are view models mapped to views through `Application.DataTemplates`.
  Composition root in `App.OnFrameworkInitializationCompleted`.
- Play view (#22): `PlayPageViewModel` (scope Play) fills the main window without the sidebar, or sits in its own `PlayWindow`
  (second monitor, placement remembered). Each frame (`RequestAnimationFrame`) the view asks `AudioService.HeardTick()`: the
  transport position mapped from the audio clock at that moment minus the output latency, so the cursor is smooth and matches
  the sound. `NotationCursor` (Notation) maps the tick through the played bars (repeats) to the written bar and interpolates
  between its drawn beats; per layout it keeps an index of each measure's beats (sorted arrays, built once), so the 17 positions of
  the smoothed cursor in every frame allocate nothing but the result (#206). Page flip: when the cursor enters the last visible system, that system becomes the top of the page.
  The practice tempo scales the tempo map (`AudioService.TempoFactor`); the transport keeps the musical position and the drum
  MIDI is rebuilt for the new map. Play counts in before the start bar; the drums stay silent during a count-in in front of a
  later bar.
- Loops (#23): the loop is part of `TransportState` (a pure wrap from the loop end to its start, also after a count-in in front
  of it). `AudioEngine` splits a buffer that crosses the loop end into two `MixBlock`s, so no source ever sees a block across
  it. The metronome reschedules at the wrap but keeps the last click ringing; the drum feeder writes up to the loop end and starts
  the next round at the loop start (with the spare exporter), so the ring holds the loop seamlessly and the audio thread treats
  the wrap as expected, not as a jump (tested: hits on every beat across three rounds, no underruns).
- Editor playback (#23): Space plays the bar, Shift+Space from the bar to the end, L loops; the editor follows the playing bar and
  `StepGridView.PlayStep` highlights the sounding step. Edits while playing go to `AudioService.SongChanged`, so a looped bar can
  be changed and heard at once.
- **Keyboard shortcuts** (#83): `CommandRegistry` (id, title, default gesture, scope) is the single source of truth; the main window
  dispatches key presses through it (tunnelling handler), tooltips and the cheat sheet (F1 / ?) read from it. See [shortcuts.md](shortcuts.md).
- **Editor** (#13, mockup 10): `Core.Editing.SongEditor` holds the editing session (current bar, note and bar operations, undo/redo as
  a stack of immutable `Song` snapshots, a drag stroke is one undo step, dirty state); `StepGrid` provides rows (default kit plus
  every other instrument the song uses), steps, counting labels ("1 e & a") and cells. The app shows the grid as `StepGridView`
  (custom drawn, mockup colours: blue = normal, dark = accent, light = ghost, orange outline = cursor) and the whole song as a
  horizontal `NotationView` strip with the edited bar highlighted (click a bar to edit it). Controls of #23/#52 are
  already in place, disabled, with a tooltip naming the issue.
- **Note types and sticking** (#14): `Core.Editing.NoteType` (palette of mockup 10) with rules per instrument (`AppliesTo`) and
  exclusive groups (dynamic, ornament, hi-hat state, zone). The highlighted palette type is the brush for new notes (clicks,
  painting, Enter); a palette key or button also toggles that type on the note at the cursor. Sticking R/L/— per note,
  "Auto" alternates the hands over the bar (in a chord the upper instrument leads).
- **Bar settings** (#15, #97): the Grid selector (1/8, 1/16, 1/32) is the division of every beat and the separate Triplets switch
  makes triplets the default (3/2 of the steps at that division: 3, 6 or 12 per quarter); a beat follows its
  notes (triplet notes make it a triplet beat) and can be switched with T or a click on its count, so straight and triplet
  beats mix in one bar (`StepGrid.Steps`, the grid draws every beat at the same width). The time signature changes the bar and
  the following bars up to the next change (notes beyond the new length are removed), the tempo field sets the initial tempo or
  a tempo change at the bar start, and the section field lets a section start at the bar (until the next start; "—" = none).
- **Library** (#17, mockup 05): `LibraryPageViewModel` lists the items (All / Songs / Techniques with counts, search over title,
  artist and tags, tag chips, sort by last changed or title) and shows a detail panel with a one-bar notation preview, where
  **type and tags are edited** (owner decision). Tags are chips (#161): `ItemTags` with `AddTag` / `RemoveTag`, and an
  `AutoCompleteBox` over `TagSuggestions` (the library's tags with their use count, minus the item's); the view adds on Enter or
  on a press in the suggestion list, never on the box's own selection (it selects an exact match by itself). Case does not count:
  `LibraryRepository.CleanTags` gives a tag the spelling the library already uses (lowest item id), on `Add` and `SetTags`. The editor saves with Ctrl+S: a new item becomes a Technique without tags, an
  existing one gets new content and title but keeps type and tags (`LibraryRepository.Update`). Saves run one after another.
  Opening another item, "New exercise" or closing the window with unsaved changes asks **Save / Discard / Cancel** through the
  `DialogHost` overlay (Enter = main answer, Esc = cancel). `LibraryService` runs the repository on the thread pool and returns
  to the UI thread; changes are queued and run in the order they were made (#40: quick edits must not overtake each other); it migrates the database in the background at start, and the first list load is posted to the dispatcher.
  Practice values (tempo progress, accuracy, last practised) and Practise / Perform / Import / Export / History are in place
  but disabled until their issues.
- Shared control looks of the mockups (card, buttons, field labels, segmented control, key hints, badges, chips, table rows)
  live in `Styles/Controls.axaml`; badge colours are theme tokens in `Styles/Theme.axaml`. Tooltips open below their control
  (above it near the screen's bottom edge) with no offset, never at the pointer (`:is(Control)` style, #191): Windows slid a
  pointer-placed tooltip over the pointer near the bottom edge, and the next click only closed it.
- Free-play metronome (#148): `MetronomePageViewModel` loops a silent, empty bar of the chosen metre (`AudioService.PlayAsync`, loop,
  no count-in, the song mix cleared, the click unmuted) at BPM × 4 / denominator quarter notes, so the click runs on the same audio
  clock and sounds as in the play view; the view's timer lights the beat from `HeardPosition` and notices a song taking the
  transport over. Ctrl+1 … Ctrl+6 are bound to their pages, not to positions in the sidebar.
- Help (#171): topics in `docs/help/*.md` ("# Title", a "> summary" quote; links between topics as `x.md`; `order.txt` for the
  list; `images/`). `tools/HelpBuilder` (Markdig, BSD-2-Clause, build tool only) turns them into self-contained HTML pages with the
  topic list on each (light / dark from `prefers-color-scheme`) and `topics.tsv` (id, title, summary, plain text). The App project
  references it for the build order only, runs it when the Markdown changed (`BuildHelp`, incremental) and ships the output under
  `Help` (`IncludeHelp`, qualified metadata so other `None` items are not touched). `HelpTopics` reads the list and opens a page
  in the default browser; the Help page searches the text; F1 (`MainWindowViewModel.CurrentHelpTopic`) maps the shown view to
  its topic.
- Logo and start (#170): `Controls/LogoMark` draws the mark as vectors (96 × 96 grid); `tools/IconMaker` (SkiaSharp) draws the same
  shapes into `Assets/drumpilot.ico` (16–256 px, PNG entries; lines at least a pixel wide below 32 px), the exe's `ApplicationIcon`
  and the windows' icon. Building the view models and the main window blocks the UI thread (≈ 0.4 + 1.3 s), so a timer cannot
  decide on a splash: `App` shows `SplashWindow` when the last start (`AppSettings.LastStartMs`, from `Program.Started` to the
  main window's `Opened`) took longer than 0.5 s or there was none, then builds in two steps posted at background priority, so
  the splash draws its status between them; the main window closes it when it opens. A start that loads a VST3 instrument for the
  kit (`AudioService.StartPlugin`) always shows it: the main window is shown once `WhenKitStartedAsync` (the engine started,
  `VstLoad` done) completes, at most 60 s later (#197).
- Version (#172): `<Version>` in `Directory.Build.props` (`major.minor.patch`, see [workflow.md](workflow.md)); the SDK appends the commit to the
  informational version, `AssemblyMetadata("BuildDate")` stamps the date. `AppInfo` reads them; the **build id** (#202) is the
  commit's short hash (`AppInfo.BuildId`, 7 characters; the HEAD commit, so a build with uncommitted changes shows the commit it is
  based on), shown as `AppInfo.VersionText` ("0.1.14 · Build 19a02de") on the About page, the splash and in "Copy version info",
  and as `buildId` in the dev MCP `app_status` and the product bridge's `status`.
- Open source (#81): GPL-3.0-or-later (`LICENSE`), the shipped parts' licences in `THIRD-PARTY-NOTICES.md`; both are copied next to the exe
  (`LICENSE.txt`, `THIRD-PARTY-NOTICES.md`) and opened from the About page. `AboutPageViewModel` holds the public URLs: the GitHub
  repository and its issues, PayPal and GitHub Sponsors (also in `.github/FUNDING.yml` and the README). The licence texts and
  notices of every shipped part are in `licenses/` (collected by `tools/licenses/Update-ThirdPartyLicenses.ps1`, installed next to
  the exe); the transitive ones (SQLitePCLRaw, ANGLE, MicroCom, Tmds.DBus, MsQuic, the libraries inside pdfium.dll) are listed in
  THIRD-PARTY-NOTICES.md, not in the table below. The build no longer ships `HelpBuilder.exe` (`Private="false"` on its reference).
- UI settings (theme, window placement) and the ASIO output (#18) in `%LOCALAPPDATA%\Drumpilot\settings.json` (`SettingsStore`); everything else goes into SQLite.
  `SettingsStore.Load` keeps the parsed settings per file and reads the file again only when its write time or size changed (#206:
  it holds the plug-ins' states, hundreds of KB, and was parsed at every read).
- The notated drums (#209): `AudioService.IsPracticing` (the play view is open, `MainWindowViewModel.OnIsPlayOpenChanged`) makes the
  Drums channel follow the song's mix, else `DrumPlaybackSettings.Enabled` ("Play the notated drums while practising", off by default;
  `AppSettings.WithNotatedDrumsOffOnce` switches a setup from before once at start). Elsewhere it plays unless the editor's mixer
  mutes it for the session (`OtherDrumsMuted`); that mute is not part of the song's mix.
- Performance while playing (#206): the audio callback must never wait. Collections stop every managed thread, the audio thread too,
  so the app runs with `GCLatencyMode.SustainedLowLatency` (`Program.Main`: no blocking full collections), and the hot paths keep
  their allocations down: the play view's frame (cursor index, strength bars computed only while a bar falls), the settings cache,
  the idle synth, and the sample-kit load (decoded and mixed in pooled buffers, one copy each kept). Measured with the numbers above.
- Theme tokens (light/dark) in `Styles/Theme.axaml`, used via `DynamicResource`. Control sizes (#189): `ControlHeight` (32) is the
  height of `Button.mock` (also `.small`; multi-line card buttons opt out with `.tall`), `Border.seg` and the tempo box; segmented
  groups lay their items out in a one-row `UniformGrid`, so every segment is as wide as the longest. A button whose label changes keeps
  its widest label's width by stacking all labels invisibly (`ItemsControl.widest`). The dev bridge's `get_controls` reports each
  control's rendered size, to check heights across views.
- Narrow windows (#173): `MainWindow` sets the class `compact` below 1200 px client width; styles under `:is(Window).compact` collapse
  the sidebar to icons, shrink page margins and hide the editor's action labels. Views that need it react to their own width in
  code-behind with a class (library table `narrow` / `narrower`, play header `narrow`, summary `narrowSummary`, MIDI tab `narrow`).
  Minimum window size 1024 × 640.
- Distribution (#175): `tools/installer/Publish-Win64.ps1` publishes win-x64 self-contained into `artifacts/publish/win-x64`
  without .pdb / .lib (≈ 233 MB, the Spleeter models included); `tools/installer/Drumpilot.iss` (Inno Setup 6) installs it per user
  to `%LOCALAPPDATA%\Programs\Drumpilot` (fixed folder, cleared on upgrade; the data in `%LOCALAPPDATA%\Drumpilot` is never
  touched); `tools/installer/build-release.ps1 [-Upload]` builds `artifacts/Drumpilot-Setup-<version>.exe` and uploads it to the
  Gitea release `v<version>`. `tools/publish-app.ps1` mirrors the same build into that folder for a PC without the setup; it refuses when the setup's
  uninstall entry exists (the owner installs the releases with the setup since 0.1.13).
- The play view is a custom control: a render loop on `CompositionTarget`-like ticks reads the latest playback position and judgement snapshot.
- Localization: `Resources/Strings.resx`, strongly typed class generated at build time (`StronglyTyped*` metadata); English only for now.
- Themes: light (default) and dark. The notation follows the theme (#105): dark paper with light staff and symbols (alphaTab
  `RenderingResources` colours, overlay ink in `NotationView`); the feedback colours are the same in both.
- Feedback colours (#87): `Services/FeedbackPalette` holds the normal and the colour-blind safe (Okabe-Ito) palette; `Apply`
  (at startup and from Settings → Appearance) replaces the app-level `PerfectBrush`, `EarlyBrush`, `LateBrush`, `MissedBrush`
  (all views use them through `DynamicResource`) and raises `Changed` for the notation's layers. It also sets the grade brushes
  `Grade{F…S}Brush` / `Grade{F…S}InkBrush` (#149); styles pick them by the grade letter in `Tag` (`Border.grade[Tag=A]`,
  `ProgressBar.accuracy[Tag=A]`, `Arc.accuracy[Tag=A]`). `AccuracyGrades` formats `92 % (Normal)` and gives an accuracy's grade
  band; `ItemPractice.LastDifficulty` carries the last run's difficulty to the library.
- Preset suggestion (#113): `Services/PresetSuggestion.For` decides from the item's stored runs (`PlayPageViewModel.LoadRuns`,
  loaded after the run is stored) and the summary shows it (`RunSummaryViewModel.Suggestion`, `TakeSuggestion` sets the preset).
- Charts: ScottPlot.Avalonia (MIT).

## MCP server: dev and product tools (#71, #69)
`Drumpilot.Mcp` (stdio MCP server) has two tool sets. The **dev tools** start/stop the app and talk over a named pipe to
`DevBridgeHost`, which exists only in Debug builds ([dev-mcp.md](dev-mcp.md)). The **product tools** ([mcp-product.md](mcp-product.md))
read the user's library directly from the database, read-only (`Drumpilot.Data` repositories on `DrumpilotDb.ReadOnly(path)`),
so they work while the app is closed; their writes (tags, a new exercise, a book import) go over the **product bridge**
(`Services/ProductBridgeHost`, Debug and Release), whose pipe name holds a hash of the data folder (`ProductBridge.PipeName`), so
the server reaches the app of the same library. Writes run on the UI thread through `LibraryService`, like a change made in the app.
`Drumpilot.DevBridge` holds the shared protocol (one JSON line each way, current Windows user only). Exercises travel as step-grid
text (`DrumGrid.ParseBars` / `DrumGrid.Write`). The coach (#70) adds `WeakSpots` (Data: per instrument and per tempo band from the
stored hits), the product method `createCourse` and the MCP prompt `practice_coach` (`CoachPrompt`). Import cleanup (#128): `NoteSuggestion` (Core) points at
a note of the converted file and applies accepted changes; `ImportPageViewModel` keeps the suggestions (open / accepted / rejected),
applies the accepted ones over the conversion (`Edited`: preview, playability check, result), and highlights the open ones in the
preview through the notation's feedback layers (`SuggestionColors`); product methods `importRead` / `importSuggest`, prompt `import_cleanup`.
Shipped with the app (#195): `Publish-Win64.ps1` publishes the server as one compressed self-contained file into the app folder's
`mcp` folder (its own runtime, so its packages never clash with the app's), and the installer takes it along. The player's switch
`AppSettings.AssistantEnabled` (Settings → Library) is read from `settings.json` by `ProductBridge.IsEnabled`: `ProductData` checks it
before every read or write, `ProductBridgeHost` for every method but `status`. Without a checkout `AppController.HasRepository` is
false and the dev tools that build or start the app refuse.

## Dependencies
Every dependency must satisfy [ADR-0006](decisions/ADR-0006-license-policy.md). Versions are managed centrally in `Directory.Packages.props` (Central Package Management).

| Package | License | Purpose | Status |
|---|---|---|---|
| Avalonia 12 | MIT | UI framework | in use |
| CommunityToolkit.Mvvm | MIT | MVVM | in use |
| NAudio 3.3 (.Core, .Asio, .Wasapi, .WinMM, .Midi) | MIT | ASIO and Windows (WASAPI) output, MIDI input, MIDI files, decoding | accepted (spikes #5–#7) |
| System.Speech 10.0 | MIT | Spoken count-in, generated on the PC with the Windows voices (#20) | accepted |
| AlphaTab 1.8.x | MPL-2.0 | Notation, import, SoundFont synth | accepted (ADR-0002) |
| AlphaSkia (+ Skia) | BSD-3-Clause | alphaTab's drawing backend | accepted (ADR-0002) |
| Bravura (embedded in alphaTab) | SIL OFL 1.1 | Music symbols of the notation | in use |
| Sonivox SoundFont (sonivox.sf2, bundled) | Apache-2.0 | Default sounds of the drum playback (#21) | accepted |
| Naked Drums (Wilkinson Audio, SFZ by kinwie; curated mix bundled in `Kits/NakedDrums`) | CC BY 4.0 (attribution in the app and LICENSE.txt) | Default sample kit (#86) | accepted |
| VST 3 SDK 3.8.1 (Steinberg; hosting classes compiled into `vsthost.dll`, not in the repository: `build.ps1` fetches it) | MIT | Hosting VST3 instruments (#110) | in use (spike #188) |
| Krafs.Publicizer 2.3 | MIT | Build-time access to alphaTab internals for the drum renderer | in use (ADR-0007) |
| bblanchon.PDFium.Win32 (PDFium binaries) | BSD-3-Clause / Apache-2.0 (package MIT) | Renders PDF pages and reads their text for the PDF import (#73) | in use |
| SoundTouch.Net 2.3.2 (managed port of SoundTouch) | LGPL-2.1-or-later | Time-stretch for backing tracks (#65) | in use |
| Microsoft.ML.OnnxRuntime | MIT | Runs the drum-removal models (ADR-0008) | accepted (spike #137) |
| Spleeter 4stems ONNX (Best-Practice export of Deezer's model, bundled) | weights MIT, graph Apache-2.0 | Drum removal (ADR-0008) | accepted (spike #137) |
| Microsoft.EntityFrameworkCore.Sqlite 10 (+ .Design, dotnet-ef tool) | MIT | Data, migrations | in use (#16) |
| ScottPlot.Avalonia | MIT | Charts | planned (M8) |
| ModelContextProtocol 2.3 (+ Microsoft.Extensions.Hosting) | Apache-2.0 / MIT | MCP server (dev and product tools) | in use |
| xUnit v3 (Microsoft.Testing.Platform) | Apache-2.0 | Tests | in use |
| Shouldly | BSD-3-Clause | Test assertions (FluentAssertions avoided: commercial license) | in use |
| Inno Setup 6 (build tool, not shipped) | Inno Setup licence (free for any use; commercial users are asked to buy a licence since 6.5) | builds the Windows installer (#175, `tools/installer`; 6.7.3 via `winget install JRSoftware.InnoSetup`) | in use (owner decision on #175) |
