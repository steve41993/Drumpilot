# Starter library (#56)

Drumpilot ships four courses of technique exercises. They are written for Drumpilot (own work) and may be shipped and shared
freely. They form the **built-in book** "Drumpilot Starter Book" (#143, key `drumpilot.starter`, `StarterLibrary.Book`): on the
first start of a profile it is put on the Courses page. Its exercises are **bundled**: they live on the Courses page only and do not
appear in the Library (owner decision), nor in the list of library items a course can add. The book is read-only (its courses cannot be
renamed, changed or deleted) and is never removed; it can be folded away. A newer app version installs the book again when
`StarterLibrary.Version` (remembered in the settings) is higher: new courses and exercises are added, changed ones updated, and the
progress stays. Starter courses of profiles from before books (version 3 and older) join the book. More books are imported from
files: [book-format.md](book-format.md).

The content lives in code: `src/Drumpilot.Core/Content/StarterLibrary.cs`, written as step grids (`DrumGrid`: one line per
instrument, one character per step, plus a sticking line).
Every exercise is written at its BPM goal, the tempo Perform plays at; Practice starts at 60 BPM (or one step above the best clean
tempo) and the tempo progression raises it by 5 BPM after 5 clean loops (docs/judging.md). An exercise is done with an A or better in Perform at
its goal tempo (#54), which unlocks the next one.

| Course | Exercises (goal BPM) |
|---|---|
| **Timing Foundations** (goals 60–100) | Quarter notes (80), Eighth notes (90), Eighth-note triplets (80), Sixteenth notes (80), Subdivision ladder (quarters, 8ths, triplets, 16ths; 80), Slow backbeat (60), Backbeat on 2 and 4 (with the hi-hat foot; try it with the gap click, 100), Offbeat eighths (100) |
| **Hand Technique 1** (goals 90–120) | Single stroke roll (120), Double stroke roll (110), Single paradiddle (110), Double paradiddle (100), Paradiddle-diddle (100), Flams (90), Flam accent (90), Drags (90), Five-stroke roll (32nds, 90), Seven-stroke roll (16th triplets, 90), Nine-stroke roll (32nds, 90), Moving accents (on 1 / e / & / a, 110) |
| **Groove Basics** (goals 80–120) | Rock beat (100), Rock beat, kick on 3 and (100), Kick variations (100), Sixteenth hi-hat groove (85), Open hi-hat on 4 and (100), Crash on one (100), One-bar fill (groove + 16th fill around the toms, 90), Four-bar phrase (3 bars groove + fill, 100) |
| **Styles** | Funk with ghost notes (90), Shuffle (110), Half-time shuffle (80), Jazz ride pattern (with the hi-hat foot on 2 and 4, 120), Bossa nova (cross-stick clave, 120), Double bass sixteenths (120), Double bass gallop (120) |

Every course says what it is about and what to look out for (shown on the Courses page, editable); every exercise has its own
"Look out for" text, shown with it on the Courses page and on the ⓘ next to the title in the play view.

**Double bass**: the left foot's kick (**Kick 2**) is written one step below the kick, on the bottom staff line (owner). The
editor has a Kick 2 row under the kick. For judging, both are the same pad, so a double pedal on one trigger works; a kit with a
second kick trigger can map it as "Kick 2 (left foot)".

Rudiments carry their sticking (R / L under the notes) and accents. Grooves are written for a standard kit: hi-hat, snare,
kick, three toms, crash and ride.

Adding content: write the exercise in `StarterLibrary.cs`. The tests check that it validates, is playable (#127), survives
storage and that its goal lies in its course's range. Raise `StarterLibrary.Version` when the content changes: profiles with an
older version get the new courses, and their starter exercises the new notes and texts (the progress stays). Version 2 added the
descriptions and Kick 2, version 3 writes every exercise at its goal tempo, version 4 makes the courses the built-in book (#143).
