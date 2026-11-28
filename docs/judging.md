# Judging specification

How a played hit is matched to a notated note and rated. This document is the reference for the judging engine
(`Drumpilot.Core`) and its unit tests.

## Ratings
| Rating | Meaning | Colour (light theme) |
|---|---|---|
| **Perfect** | Correct pad, offset within the *perfect* window | green `#00B84A` |
| **Early** | Correct pad, before the note, outside *perfect* but inside the *hit* window | blue `#1E6BFF` |
| **Late** | Correct pad, after the note, outside *perfect* but inside the *hit* window | orange `#FF8A00` |
| **Missed** | No matching hit inside the *hit* window | red `#F0182D` |
| **Wrong** | A hit that matches no expected note (wrong pad, or an extra hit) | dark grey `#5F6670` (dark theme: `#AEB4BD`) |

The colours were made more vivid in #29 (owner, 2026-11-01): on a monitor with weak colours the first palette's violet, grey and
green looked almost the same. Early is blue now, and Wrong is darker than Perfect, so they also differ in brightness.

The **signed offset** in ms (negative = early) is stored for every matched hit, whatever its rating.

## Timing windows (difficulty presets)
Fixed milliseconds, **independent of tempo** ([ADR-0004](decisions/ADR-0004-timing-presets.md)).

| Preset | Perfect | Early/Late (hit window) | Missed beyond |
|---|---|---|---|
| Easy | ±55 ms | ±95 ms | 155 ms |
| Normal *(default)* | ±40 ms | ±65 ms | 125 ms |
| Hard | ±25 ms | ±45 ms | 95 ms |
| Pro | ±15 ms | ±30 ms | 65 ms |

Eased in #113 (2026-11-06, owner decision): the first values (Easy ±45 / ±90 / 150, Normal ±30 / ±60 / 120, Hard ±18 / ±40 / 90, Pro
±10 / ±25 / 60) were too tight in practice, above all Pro, which judges every Perform run: an advanced player (SD 15 ms) had about
one note in ten counted as missed. The Perfect windows were widened to the owner's values, the hit and missed windows by 5 ms.

**Preset suggestion (#113, owner decision 2026-11-17).** After a run, the run summary looks at the **last 5 runs** of the same library
item on the current preset and suggests another one with a button ("Switch to Hard"):

- **Harder** (Easy → Normal → Hard → Pro) when all 5 had **≥ 95 % Perfect** (Perfect notes / notes) at the goal tempo or faster (a
  technique's BPM goal, a song's own tempo).
- **Easier** when all 5 stayed **below 60 % Perfect**.

Only Practice runs count that judged at least the notes of one pass through the item: a song played to the end, a technique (which
loops by itself) played once round. Perform is always judged at Pro, so its runs don't count, and neither do wait-mode runs (no timing)
or runs from the editor (not linked to the library item). Custom windows get no suggestion, nor is there anything above Pro or below
Easy. The suggestion only appears with the score on (#46), as it lives in the summary.

The choice is global (play view, D, or Settings → Practice, #31); **Custom** sets all three windows (kept in order: Perfect &lt; Early/Late &lt; missed beyond).

### Research background (2026-10-29)
What drummers achieve when playing against a metronome:

| Measure | Value | Source |
|---|---|---|
| Professional drummers' mean offset from the click | −13 to +10 ms; snare/kick ≈ 10 ms *early* at 60/120 BPM, hi-hat ≈ 10 ms *late* at 200 BPM | Fujii et al. 2011 (15 pros, 60/120/200 BPM) |
| Their spread (SD) | 10–16 ms | Fujii et al. 2011 |
| Total timing variability, fixed pattern | 6–11 ms per drummer | Hellmer & Madison 2015 |
| Random (unintended) noise in rock grooves | ≈ 3 ms SD; the rest is systematic "feel" | Hellmer & Madison 2015 |
| Pros, 128 events at 300 ms intervals | 8.3 ms SD (2.8 % of the interval) | Madison (cited in later work) |
| Smallest perceivable interval change | ≈ 3–6 % of the interval (≈ 8–15 ms for 8ths at 120 BPM) | Hirsh et al. 1990 |
| Rhythm-game windows for comparison | Drum Hero: Perfect ±22.5 / Good ±75 / Miss > 135 ms; Rock Band: 140 ms total window by default | game documentation |

Expected share of hits inside the **Perfect** window, assuming normally distributed offsets around the click.
The beginner SD is an estimate, not a measured value:

| Perfect window | Pro (SD 10 ms) | Advanced (SD 15) | Intermediate (SD 20) | Beginner (SD 30) |
|---|---|---|---|---|
| Easy ±55 | ≈ 100 % | ≈ 100 % | 99.4 % | 93 % |
| Normal ±40 | ≈ 100 % | 99.2 % | 95 % | 82 % |
| Hard ±25 | 98.8 % | 90 % | 79 % | 60 % |
| Pro ±15 | 87 % | 68 % | 55 % | 38 % |

Conclusions:
- After #113: Normal suits beginners and intermediates, Hard is where advanced players reach ≈ 90 % Perfect, and Pro asks for
  professional consistency (87 % Perfect at SD 10 ms). Before, Pro gave even professionals only about two thirds Perfect.
- **Calibration must not absorb the player's rushing.** Professionals play ≈ 10 ms ahead on average. A tap-along calibration that removes the mean offset would hide this habit. Hardware latency should be measured separately (device-reported latency, optional audio loopback test), and the player's mean offset is shown as a statistic ("you rush by 9 ms"), not compensated. See the latency calibration issue.
- **Preset suggestion:** built in #113 from the stored runs (see above): 5 runs in a row with ≥ 95 % Perfect at the goal tempo suggest the next harder preset.
- Fast tempi change the picture (hi-hat lag at 200 BPM), which is another reason for the window capping below.

Sources:
- Fujii, Hirashima, Kudo et al. (2011), *Synchronization Error of Drum Kit Playing with a Metronome at Different Tempi by Professional Drummers*, Music Perception 28(5). https://online.ucpress.edu/mp/article-abstract/28/5/491/62515
- Hellmer & Madison (2015), *Quantifying Microtiming Patterning and Variability in Drum Kit Recordings*, Music Perception 33(2). https://www.researchgate.net/publication/286640008
- Räsänen et al. (2015), *Fluctuations of Hi-Hat Timing and Dynamics in a Virtuoso Drum Track*, PLOS ONE. https://journals.plos.org/plosone/article?id=10.1371%2Fjournal.pone.0127902
- Hirsh, Monahan, Grant & Singh (1990), *Studies in auditory timing: 1. Simple patterns*, Perception & Psychophysics. https://link.springer.com/article/10.3758/BF03205262
- Drum Hero judgement windows: https://github.com/jdpc-dev/drum-hero · Rock Band hit window: https://halffull.org/2024/11/19/recreating-rock-band-drums/

Two hits less than ~20 ms apart start to sound like a flam.

Between the *hit window* and the *missed beyond* limit, a hit still matches the note (so it is not counted as an extra
"Wrong" hit), but the note is rated **Missed**. This avoids double penalties for very sloppy hits. Its offset is kept
(`JudgementReason.TooFar`), so the red head gets the ◀ / ▶ of an early or late hit in the Early or Late colour (#213): you see
which way you were off. A note that was not played at all has no arrow.

**Window capping:** for each note, the windows are capped at 45 % of the distance to the previous/next note on the same
instrument group. Fast 16ths at high tempo therefore never compete for the same hit.

## Matching algorithm (v1)
For each incoming hit `h` (after mapping and latency compensation):
1. Find candidate notes: not yet matched, inside the capped *missed beyond* window around `h.time`.
2. Prefer candidates with a **matching instrument** (strict: exact instrument + zone; lenient: same `InstrumentGroup`).
   Among those, pick the one with the smallest |offset|.
3. If no instrument matches but another unmatched note lies in the window → the hit is **Wrong** (wrong pad). That note
   stays unmatched and can still be hit correctly; if not, it becomes Missed.
4. If there are no candidates at all → **Wrong** (extra hit), drawn as a grey ghost mark at the hit position.
5. A note whose *missed beyond* window has passed without a match → **Missed**.

Chords (several notes at the same time) are matched independently per instrument. The module sends the notes of one chord up to ≈ 2.5 ms apart (spike #6), so the engine must not interpret this spread as
early/late differences between the chord notes.

### Implementation notes (v1, #27)
`Drumpilot.Core.Judging`: `JudgingEngine` (matching), `JudgingTally` (counts, accuracy, score, offsets), `JudgingSettings`
(presets), `ExpectedNote.From(timeline, tempoMap)` (notes in ms at the practice tempo).
- Window edges count as the better rating (exactly ±40 ms is Perfect on Normal).
- The 45 % cap applies to all three windows (Perfect, hit, missed beyond) on the side of the neighbour.
- Notes of one group less than 5 ms apart count as simultaneous (a chord): they do not cap each other.
- Lenient mode prefers the exact instrument and zone among the matching notes (a crash 2 hit on a crash 1 + crash 2 chord takes
  the crash 2 note), then the smaller offset.
- A hit from a pad the mapping does not know is Wrong.
- The engine is fed in arrival order on one thread: `Hit(hit)` per hit, `Advance(now)` for notes whose window passed, `Finish()` at the end.
- First check with real playing: the owner's steadiest 26 snare hits (≈ 151 ms apart, WinRT capture) lie 5.8 ms (SD) around
  their fitted grid: Normal and Hard rate all 26 Perfect, Pro 24 Perfect + 1 Early + 1 Late.
- First latency test with the kit (2026-11-01, #28; Crimson II via the "Alesis 3" splitter, 90 BPM): 12/12 valid hits,
  mean −17.0 ms, SD 16.7 ms (flagged uneven; one hit at −50 ms, without it SD ≈ 13.8 ms). Hardware = 3.5 ms reported output
  + 3 ms MIDI estimate, so the player is ≈ 23.5 ms ahead of the click. This is the negative mean asynchrony known from tapping
  studies, so the hardware part cannot be read from playing along and the split relies on the reported values. The SD to
  a click is clearly higher than the 5.8 ms of the free snare run above.

## Strictness
| Setting | Correct when | Default for |
|---|---|---|
| Lenient | Same instrument group (any crash, ride bow/bell, snare head/rim/cross-stick) | Songs |
| Strict | Exact instrument and zone/articulation | Technique |

Kick and kick 2 (left foot, #56) count as the same pad, also when strict: a double pedal usually plays the one kick trigger.

Implemented in #47: the defaults are saved per practice type (Settings → Practice → Strictness); the play view's **Pads: Lenient /
Strict** switch (Shift+D) changes the one of the type that plays, and is locked in Perform (which uses the type's choice with the Pro
windows). Under strict judging, a hit on the right group but another pad or zone (crash 2 for crash 1, rim for head, tom 2 for tom 1)
is **Wrong** with the reason *wrong zone* (`JudgementReason.WrongZone`); the note stays open and can still be hit right. Wait mode
uses the same pad rules.

## Hi-hat (M6)
- The hi-hat pedal CC value (usually CC4, 0 = open … 127 = closed, depending on the module) is attached to every hi-hat hit.
- Notated *open* (`o`) requires CC below the open threshold; notated *closed* (`+` or default) requires CC above it.
  Half-open counts as open, unless the pedal is calibrated for half-open (#77, below). The threshold is part of the mapping profile
  (calibrated in the learn wizard).
- Foot chick (pedal) and foot splash are separate notes (`HiHatPedal`).
- Violation under strict mode → Wrong; under lenient mode → correct, with a warning in the stats.

Implemented in #48: the MIDI input already reads the pedal (the profile's controller and open threshold, learn wizard) and marks each
hi-hat hit open or closed (#25, #118: without pedal messages, a module's separate open-hi-hat note decides). Judging compares that with
the note: notated `o` or half-open = open, `+` or nothing = closed; only `HiHat` notes, not the pedal note, nor other cymbals.
Strict: a mismatch is **Wrong** (`JudgementReason.HiHatOpenClosed`) and the note stays open for the right hit. Lenient: the hit counts
with its rating and keeps the reason as a warning; the note's tooltip says "Played open, notated closed (pedal)" and the run summary
counts them ("⚠ Hi-hat: 3 note(s) played with the pedal in another position than notated …", `JudgingTally.HiHatOpenClosed`). Wait
mode uses the same rule.

**Half-open (#77, owner decision 2026-11-17).** The profile gets a second threshold, `HiHatClosedFrom`: below `HiHatOpenBelow` the
pedal is open, from there up to `HiHatClosedFrom` half-open, from it closed. *Settings → MIDI → Calibrate pedal* sets both in three
steps:

1. Move the pedal fully open and closed: the controller and its range.
2. Play the hi-hat closed as usual: the median pedal value at those hits. Played closed is often short of the pedal's end, so the
   closed threshold comes from the hits.
3. Play it half-open: the median pedal value at those hits.

Only hi-hat hits count in steps 2 and 3. The thresholds lie half way between fully open (the range's start) and half-open, and between
half-open and closed as played. Half-open closer than 10 to either gives no band: then half-open still counts as open.

A hi-hat hit from a calibrated pedal (`PlayedHit.HiHatThreeLevels`) is judged on three levels: notated `o` needs open, the half-open
head (`ø`) half-open, `+` or nothing closed. A level off is the same `HiHatOpenClosed` as above: Wrong under strict, a warning under
lenient. Hits without pedal data, or from a profile without the calibration, keep the two-level rule. The hit monitor names the
position of each hi-hat hit ("Hi-hat · bow · half-open (pedal 76)"), and the drum sounds play a notated half-open hi-hat in the middle of
the band.

Owner's kit (Alesis Crimson II, 2026-11-22):
- Range CC 4, 0–126; played closed at 127, half-open at 63–84.
- Thresholds: open below 33, half-open 33–96, closed from 97.
- Live check: open hits read open (pedal 0), half-open hits half-open (pedal 67–84).
- Its hi-hat sends notes 8 (bow) and 22 / 23 (edge) in every position, so the pedal alone decides. The Crimson preset now maps them.

## Dynamics (M6)
Absolute velocities differ between pads and modules, so dynamics are judged by **relative contrast**:
- Reference = median velocity of the *normal* (unaccented, non-ghost) hits of the same instrument group within ±1 measure.
- **Accent**: velocity ≥ reference × (1 + accentContrast), default +25 %.
- **Ghost**: velocity ≤ reference × (1 − ghostContrast), default −40 %.
- **Normal**: neither.

This handles patterns like 8th-note hi-hats with alternating accents (which sound like quarters): notate them as
accent/normal and the contrast is checked. Dynamics results are a separate score dimension and do not change the timing rating.
Per-pad velocity normalisation is part of the mapping profile.

Implemented in #49 (`Drumpilot.Core.Judging.Dynamics`): only hit notes (Perfect / Early / Late) are judged, and only when normal hits of
their group lie within ±1 played bar (loop rounds share their bars); the reference includes the note itself when it is normal.
- **Dynamics score** = notes played with the notated dynamic / judged notes, 0–100, in the run summary (its tooltip: "6 of 7 notes …").
- The summary's **Dynamics** line: the mean contrast of the accents and of the ghost notes against their targets ("Accents +12 %
  louder than the normal hits (target +25 %) · ghost notes −35 % (target −40 %)"); the **Velocity** column per instrument: *even* when the
  normal hits vary less than 15 % (SD / mean), else *uneven* (mockup 04).
- **Velocity indicator** in the play view, next to the streak: the last hit's velocity as a bar and "Velocity 104 · accent ✓" or
  "Velocity 90 · normal, notated accent" (orange), judged against the run so far; the note's tooltip has the same line.
- The contrasts are the defaults above (not configurable yet). Perform grading with dynamics follows in #51.

## Ornaments (M6)
- **Flam**: the main note is timed as usual; one grace hit (any hand, same group) must occur 15–60 ms before it.
- **Drag**: two grace hits within 15–90 ms before the main note.
- **Buzz roll**: at least *n* hits (default 3 per 8th at the current tempo) within the span; no individual timing.
- Missing grace notes give an *ornament* error (separate score dimension); the main note's rating is unaffected.

Implemented in #50 (`JudgingEngine`, `OrnamentRules`):
- A hit of the note's group at least 15 ms before an open flam or drag note that still lacks grace notes is taken as a grace note
  (`Rating.Stroke`), not as an early main hit; the main hit is rated as usual. If no main hit follows, the last grace note becomes the
  main hit when the window has passed (rated by its offset) and the ornament lacks its grace note.
- After a buzz note's main hit, hits of its group within its span (until the next note of the group, else a quarter) are strokes as
  long as no note takes them for a real hit. Needed: 3 strokes per 8th of the span at the practice tempo, the main hit included
  (at least 2).
- Each ornament's outcome is a `Rating.Ornament` judgement (flam / drag: when the main hit comes; buzz: when its span is over); a
  missed note has none. Strokes and outcomes are no notes: they change neither the counters nor accuracy, score or streak.
- The note's tooltip: "Flam ✓ · grace note 34 ms before", "Drag: 1 of 2 grace note(s)", "Flam: grace note 80 ms before (15–60 ms)",
  "Buzz: 4 strokes (6 needed)"; the run summary: "Ornaments: 2 of 3 as notated · Flam 1/2 · Buzz 1/1" (`JudgingTally.OrnamentScore`).
- Wait mode does not judge ornaments (a grace note there takes the chord's note).

## Loops (#41)
A loop is judged round by round. **Seamless** (the default): the transport jumps back from the loop end to its start, and judging
counts song time on over the rounds, so a hit just before the jump that is early for the first note of the next round, or a late
hit just after it, still finds its note. Every round has its own note ids; a hit belongs to the round of the moment it arrives
(hits arrive within milliseconds). **Count-in before every round**: each round is a playback of its own; notes not hit when it
ends are missed. A round is **complete** when all its notes are decided; its tally (with the wrong hits until then) is shown as
"Loop 3 · 96 %" (✓ = a clean round, below) and listed in the run summary. A round that judging started inside of (a tempo change
or a jump in the middle) is not reported.

**Tempo changes during a run** (the tempo trainer, − / +, a typed tempo, #130): nothing is played again, so what is decided stays
decided. Judging goes on at the new tempo from where the transport is and reaches back one "missed beyond" window for the notes still
open there (a late hit on its way still finds its note). Before #130 it started over from the heard position: a note hit a little
early, just before the change, was judged again and shown as Missed (the tempo trainer steps up the moment the last note of a clean
round is hit, so this hit exactly that note).

## Gap click (#44)
The metronome leaves bars out (or clicks only some beats); the judging is unchanged. Each note's judgement is counted for the bar as it
was heard: silent or clicked (an early hit for the next bar counts for that one). The run summary shows the mean offset of both, so
the drift without the click shows. **Progressive** silences the last 1–3 of every four bars (starting with 1): after each four bars,
the silent ones on time (no miss, mean offset within the Perfect window) add one silent bar; a miss or a mean offset beyond the
Early / Late window takes one away. Whether a bar is silent is decided when the bar before it starts (the metronome reads it at the
bar's first click), so random and progressive patterns also change from loop round to loop round.

## Wait mode (#43)
The notes are grouped into chords (the notes at one tick). The cursor waits at a chord until each of its notes was hit on a matching
pad (the same pad rules as the matching algorithm: the instrument group when lenient, the exact zone when strict; the exact pad is
preferred). Time does not count: a matching hit is Perfect, with no offset. A hit that no open note of the chord takes is Wrong and
is drawn at the chord. Nothing is ever Missed. The run's summary therefore shows how many wrong pads were hit on the way.

## Clean loop round (#131)
A complete loop round is **clean** when:
- Missed = 0,
- Wrong = 0 (a wrong pad is sloppy or confused playing, not timing), and
- Perfect / notes ≥ **80 %** (configurable in the tempo trainer menu, "Clean: Perfect at least %", 0–100).

Every note being hit is not enough: the tempo only goes up when the player locks in. The tempo trainer (#42) counts clean rounds:
Step raises the tempo after N clean rounds in a row (default 2, configurable, optionally lowering it after a failed round) and reports
"Goal reached" when the target tempo was clean N times. The ✓ of a loop round (toolbar and run summary) marks the same rule. Practice
only; Perform has its own grade. (Until #131 a clean round was the pass rule below; with no miss, its 90 % accuracy always held.)

## Pass rule (Technique, M7)
A tempo counts as **reached** when, in **N consecutive runs** (default 3) at that tempo:
- accuracy = (Perfect + Early + Late) / total notes ≥ **90 %**, and
- Missed = 0.

**Exercises (owner, #56) have no pass rule in Practice.** Practice is just practice: a technique loops by itself (without a loop of
the player's, Play repeats the whole exercise round after round until stopped) with the **tempo progression** switched on: it starts
at 60 BPM, or one step above the best clean tempo (the last step reached), never above the goal; **+5 BPM after 5 clean loops** in a
row, **−5 BPM after 10 failed loops** at one tempo; a tempo set by hand is where it goes on. Every step passed is the exercise's
progress (its best clean tempo), shown as the library does (a bar towards the goal, "best 75" / "✓ reached", "goal 90") and in the
tempo box as "75 % of goal 80". Whether an exercise is **completed** is decided in **Perform** only, which plays at that same goal
tempo (the exercises are written at it). The pass rule below still applies to songs (full runs at one tempo) and sets how many rounds
Perform plays. The summary shows no pass rule card.
Perform of a technique plays its rounds back to back and grades them together: as many rounds as its pass rule's runs, and at
least 8 bars ("Round 3 of 8"; a one-bar exercise 8 rounds, a four-bar phrase 3); the run ends after the last round. Songs play once.
Every parameter is configurable per exercise.

Implemented in #52 (`Core.Practice.PassRule`): each technique keeps its own pass rule (clean runs in a row, accuracy at least %,
missed at most; null in the database = the defaults) and its own strictness ("By type", lenient or strict), edited in the library's
detail panel (mockup 06 has them per exercise). The play view judges a technique with its own strictness when it has one; the Pads
switch then changes that one (saved). A song's goal is its original tempo (Perform plays at it); a technique's is its BPM goal.

Evaluated in #53 (`Core.Practice.PassTracker`): a **run** of the rule is a run played from bar 1 to the end at one tempo, or a complete
round of a loop over the whole exercise (the tempo trainer's loop without A–B); stopped or paused runs (#152), runs with a tempo change, partial loops
and wait mode do not count. Runs in a row are counted per tempo (another tempo starts again; per opened item, not yet across days, #57).
When the rule holds at a tempo above the item's **best clean tempo**, that tempo is stored (`LibraryItems.BestCleanBpm`); the goal is
reached when the best clean tempo is at least the goal tempo. Shown: "Goal 90 BPM · best clean 76 BPM" under the title of the play view
(mockup 01), "Pass rule: 2 of 3 clean runs at 80 BPM" in its toolbar, the pass rule card of the run summary (mockup 04), and in the
library the "Best clean" tile and the tempo progress column ("best 76 · goal 90", "✓ reached").

Courses (#54, `Core.Practice.CoursePath`): an exercise of a course is **done** with at least an **A** in Perform (owner decision from #40;
Perform plays at the goal tempo and judges at Pro, so the pass rule and the best clean tempo lead there but do not unlock by themselves).
The first exercise is open, the next one opens when the one before it is done, or earlier with "Unlock anyway"; the first open
exercise that is not done is where the course continues ("Continue at" its best clean tempo).

## Accuracy and score (summary)
- **Accuracy** = (Perfect + Early + Late) / notes.
- **Timing score** = (Perfect × 100 + (Early + Late) × 50 − Wrong × 25) / notes, floored at 0: a wrong hit costs a quarter of a
  Perfect note. (Until #30 the penalty was 25 points of the whole score per Wrong, so four wrong hits zeroed any run, however long.)
- **Mean offset** and **standard deviation** per instrument group show rushing/dragging and consistency.
- Scoring can be switched off in Practice mode (feedback only).

### Summary v2 (#58, `Core.Judging.RunAnalysis`)
- **Offset over the run:** the mean offset of the hits of each played bar, in the order played; a new loop round starts where the
  played bars jump back. The **drift** is the change of a straight line (least squares) through these points from the first to the
  last; from ±8 ms on it is named ("Drifting early"), with at least 4 bars.
- **Worst bars:** per written bar the timing score above (wrong hits counted where they were played); bars below 95 are listed,
  worst first, at most 3.
- **Insights:** notes are grouped by instrument group and position in the bar (beat and the part of the beat: on the beat, "e",
  "and", "a", triplets). A position with at least 3 hits and a mean offset of at least 10 ms rushes or drags; a position missed at
  least 3 times and in at least a quarter of its notes is "missed again and again". Per group and kind only the strongest is kept
  (a hi-hat rushing on every 8th is one finding); with the drift and the dynamics (accents below half their target contrast, ghost
  notes above half of theirs) at most 4 are shown, strongest first.

## Perform grade
A Perform run (#40) that is played to the end gets an overall grade F–S. Perform is always judged at **Pro** windows and at the
goal tempo (a song's original tempo, a technique's BPM goal), so the grade compares like with like. It comes from the run's
**overall score** (#51), weighted from the detail scores:

| Part | Weight | Score |
|---|---|---|
| Timing | 70 % | the timing score (above) |
| Dynamics | 15 % | the dynamics score (#49); only when the song has accents or ghost notes |
| Consistency | 10 % | the velocity spread of the normal hits per instrument group: 100 up to 10 % (SD / mean), 0 from 40 %, linear between, the mean over the groups |
| Ornaments | 5 % | the ornament score (#50); only when the song has flams, drags or buzz rolls |

Parts a song does not have drop out and the others are rescaled (a groove without accents or ornaments: timing 70 : consistency 10).
The owner chose these weights and kept the F–S scale of #40 (2026-11-06, #51; the earlier S–D proposal in the issue is not used):

| Grade | Overall score |
|---|---|
| S | ≥ 90 and no missed note |
| A | ≥ 80 |
| B | ≥ 70 |
| C | ≥ 60 |
| D | ≥ 50 |
| F | below 50 |

**Colours (#149).** Every grade has its own colour, the letter always on it: F red, D orange, C yellow, B blue, A green, S violet;
with the colour-blind safe palette (#87) the Okabe-Ito colours vermillion, orange, yellow, sky blue, bluish green and blue. An
accuracy is never shown without the difficulty it was judged at, e.g. `92 % (Normal)` (the run's `Difficulty`), and its bar
takes the colour of the grade band its percentage falls in on the scale above (90 % and more: S); in the run summary of a Perform
run the ring takes the run's grade.

The best grade per library item is stored (`LibraryItems.BestGrade`, with its overall score and date) and shown in the library. Courses
(#54) need at least an **A** to progress. A run stopped early (Esc, or Space held for 1 s) is not graded. The run summary shows the scores behind
the grade under its title ("Overall 91 · timing 92 · dynamics 80 · consistency 95 · ornaments 100"). The thresholds and weights are a
first proposal, to be tuned with real playing like the timing presets (#113).
