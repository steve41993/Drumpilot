# Keyboard shortcuts

Drumpilot is keyboard-first (see [vision.md](vision.md#ux-principles)). In code, every shortcut is registered in the
`CommandRegistry` (`src/Drumpilot.App/Commands`), which feeds tooltips, menus and the cheat sheet (**Shift+F1** or **?**); **F1** opens the help
for the current view (#171).
A unit test fails if two commands share a gesture in overlapping scopes. **Update this list in the same commit as a new command.**

Scopes: *Global* works everywhere; *Library*, *Editor*, *Play* and *Import* only in that view (a view's own command wins over a global one).
Plain-letter shortcuts are ignored while a text field has focus; Ctrl/Alt combinations and F-keys still work.
Editing shortcuts a text field needs itself (Ctrl+Z/Y/C/V, Ctrl+Delete) are left to it as well.
A command can have **alternative gestures** for keyboard layouts (e.g. "+" is a plain key on German keyboards and Shift+= on US ones); the
first one is shown in the UI.

| Status | Scope | Shortcut | Command | Issue |
|---|---|---|---|---|
| ✅ | Global | Ctrl+1 … Ctrl+6 | Library, Courses, Editor, Statistics, Settings, Metronome (the sidebar shows the metronome above Settings; Ctrl+5 stays Settings) | #83, #148 |
| ✅ | Global | Ctrl+, | Open settings (from the play view: with a way back, playback pauses on its bar) | #83, #117 |
| ✅ | Settings | Esc | Back to the play view when the settings were opened from it; stops the learn wizard | #117, #26 |
| ✅ | Global | F1 | Help for this view: its topic of the help in the browser (#171) | #171 |
| ✅ | Global | Shift+F1 or ? | Show keyboard shortcuts (Esc closes); "Help for this view (F1)" from there | #83, #171 |
| ✅ | Global | F11 | Toggle fullscreen | #10 |
| ✅ | Metronome | Space | Start / stop the metronome | #148 |
| ✅ | Metronome | T | Tap tempo | #148 |
| ✅ | Metronome | + / − | Faster / slower by 1 BPM | #148 |
| ✅ | Global | Ctrl+O | Import a file (Guitar Pro, MusicXML, MIDI, PDF) into the review | #38, #73 |
| ✅ | Import | Space | Play / stop the preview | #38 |
| ✅ | Import | Ctrl+S | Add to library (once every sound has a voice or is ignored) | #38 |
| ✅ | Import | Ctrl+P | Practise without saving | #38 |
| ✅ | Import | Esc | Discard the import | #38 |
| ✅ | Editor | Ctrl+Plus / Ctrl+Minus / Ctrl+0 | Zoom in / out / reset (also Ctrl+Shift+Plus and the numpad keys) | #11 |
| ✅ | Play | Space | Play / stop (counts in before the bar; stop keeps the bar) | #22 |
| ✅ | Play | P | Switch Practice / Perform (not during a run) | #40 |
| ✅ | Play | Space (Perform) | Starts the run; while it plays, **hold** Space for 1 s to stop (a tap does nothing). Esc stops at once. A stopped run is not graded | #40 |
| ✅ | Play | Home | Back to the start | #22 |
| ✅ | Play | ← / → | Previous / next bar (jumps while playing) | #22 |
| ✅ | Play | + / − | Tempo up / down (1 BPM; playback and metronome follow at once) | #22 |
| ✅ | Play | (tempo box) Enter / Esc / ↑ ↓ | Type the tempo: Enter applies it and gives the keys back to the play view (Space plays), Esc restores it, ↑ / ↓ step by 1 | #116 |
| ✅ | Play | L | Loop on/off: the last loop, or the section of the cursor (else its bar); also by dragging over bars in the notation and in the loop menu | #41 |
| ✅ | Play | A / B | The loop starts / ends at the bar of the cursor (the other end stays unless it would come first) | #41 |
| ✅ | Play | Shift+L | Loop the next section | #41 |
| ✅ | Play | T | Tempo trainer on/off (the last mode; its menu sets Step / Burst and the tempos) | #42 |
| ✅ | Play | M | Metronome on/off | #20, #22 |
| ✅ | Play | W | Wait mode on/off (Space then starts a run that waits at each chord until its pads are hit) | #43 |
| ✅ | Play | G | Gap click on/off (the last pattern; its menu chooses Pattern / Random / Progressive / Beats) | #44 |
| ✅ | Play | V | Page / scroll mode (also the Page / Scroll buttons; saved) | #45 |
| ✅ | Play | Esc | Stop / back to the library | #22 |
| ✅ | Play | Ctrl+Shift+O | Play view in its own window (second monitor) / back | #22 |
| ✅ | Play | Shift+M | Mixer: channel strips with volume, mute and solo (the metronome stays audible) | #108 |
| ✅ | Play | R | Reset score (counters and coloured notes) | #29 |
| ✅ | Play | S | Score on / off in Practice (off: only the coloured notes and wrong hits, no counters, loop percentages or run summary; also "Hide score" / "Show score"; saved) | #46 |
| ✅ | Play | D | Next difficulty (Easy → Normal → Hard → Pro → Custom); also the selector in the toolbar and Settings → Practice | #31 |
| ✅ | Play | Shift+D | Lenient / strict pads for the practice type that plays (also the "Pads" switch and Settings → Practice; saved; not in Perform) | #47 |
| ✅ | Play | Space / Esc (run summary) | Retry the run from where it started / back to the coloured notes | #30 |
| ✅ | Editor | Arrow keys, Home / End | Move the grid cursor (past the bar line into the neighbouring bar), first / last step | #13 |
| ✅ | Editor | Enter | With a brush: apply it to the cursor cell, as a click; without: toggle a plain note | #13, #100, #23 |
| ✅ | Editor | Delete or Backspace | Clear note at the cursor | #13 |
| ✅ | Editor | PageUp / PageDown | Previous / next bar | #13 |
| ✅ | Editor | Insert / Ctrl+D / Ctrl+Delete | Add empty bar / duplicate bar / delete bar | #13 |
| ✅ | Editor | A, G, F, D, Z, O, C, R, X, B, K, 0 | Brush: accent, ghost, flam, drag, buzz, open HH, closed HH, rimshot, cross-stick, bell, choke, clear types (plain hit, sticking stays; the same key again: no brush). Keys never change notes | #14, #99, #100 |
| ✅ | Editor | Esc | No brush | #99 |
| ✅ | Editor | Shift+R / Shift+L | Sticking right / left of the note at the cursor (again: clear) | #14 |
| ✅ | Editor | Shift+A / Shift+C | Alternate sticking (R/L) over the hand notes of the bar / clear the bar's sticking | #14, #96 |
| ✅ | Editor | Left / right click in the grid | Add a note with the brush or select a note (applies the brush) / remove notes (also by dragging) | #96 |
| ✅ | Editor | T (or click the beat's count) | Switch the cursor beat between straight and triplets | #15 |
| ✅ | Editor | Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) | Undo / redo | #13 |
| ✅ | Editor | Ctrl+C / Ctrl+V | Copy bar / paste over the current bar | #13 |
| ✅ | Editor | Ctrl+S | Save to library (commits a field being typed in first) | #17 |
| ✅ | Library | Ctrl+N | New exercise (opens the editor; unsaved changes are asked about) | #17 |
| ✅ | Library | Enter (or double click) | Edit the selected item | #17 |
| ✅ | Library | Delete | Delete the selected item (asks first) | #17 |
| ✅ | Library | P (or the Practise button) | Practise the selected item in the play view | #22 |
| ✅ | Library | Shift+P (or the Perform button) | Perform the selected item: the play view opens in Perform | #40 |
| ✅ | Library | F2 | Rename the selected item (focus on its title; artist next to it) | #39 |
| ✅ | Library | Ctrl+F | Search the library | #39 |
| ✅ | Courses | P (or the Continue button) | Practise the selected exercise from its best clean tempo | #54 |
| ✅ | Courses | Shift+P (or the Perform button) | Perform the selected exercise (an A or better passes it) | #54 |
| ✅ | Courses | Ctrl+N | New course (its name is ready to type) | #54 |
| ✅ | Courses | Alt+Up / Alt+Down | Move the selected exercise up or down the path | #54 |
| ✅ | Dialog | Enter / Esc | Main answer (e.g. Save) / Cancel | #17 |
| ✅ | Editor | Space / Shift+Space | Play the bar / play from the bar to the end (count-in first; again: stop). The grid highlights the step that sounds | #23 |
| ✅ | Editor | L | Loop on/off (the bar, or from the bar to the end; also while playing) | #23 |
| ✅ | Editor | Ctrl+Space | Play the whole exercise from the start (again: stop) | #106 |
| ✅ | Editor | (Play button ⌄) | The chevron of the Play button chooses what it plays: bar / from bar / song; the play shortcuts choose it too (the button shows the last used mode) | #112 |
| ✅ | Editor | Ctrl+P | Practise the exercise in the play view (also unsaved) | #106 |
| ✅ | Editor | Ctrl+Shift+K (or the Kit button) | Step input from the kit on/off: a hit sets its pad's note at the cursor step (ghost / normal / accent from the velocity, zone and open hi-hat from the mapping) and the cursor moves on; pads hit within 50 ms make a chord; past the last bar a bar is added; Ctrl+Z undoes a whole step | #84 |
| ✅ | Editor | Ctrl+B | The song's recording: Full → No drums → Drums only (the last two once its drums are removed) | #158 |
| ✅ | Settings → MIDI & Mapping | Enter / Space, Esc | Learn wizard: the focus sits on Skip (Done for the pedal), so Enter / Space press it; Esc stops learning (what was learned is kept) | #26 |
