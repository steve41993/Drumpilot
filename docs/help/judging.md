# Judging and grades

> Each hit is matched to the nearest written note of the right drum and rated by how far off it was.

## Ratings

| Rating | Meaning |
|---|---|
| **Perfect** | within the Perfect window |
| **Early** / **Late** | outside Perfect, but within the hit window |
| **Missed** | a written note nobody hit |
| **Wrong** | a hit where no note of that drum is written |

## Difficulty

The windows are fixed milliseconds, the same at every tempo. Choose them in the play view (<kbd>D</kbd>) or in
**Settings → Practice**.

| Preset | Perfect | Early / Late | Missed beyond |
|---|---|---|---|
| Easy | ±55 ms | ±95 ms | 155 ms |
| Normal | ±40 ms | ±65 ms | 125 ms |
| Hard | ±25 ms | ±45 ms | 95 ms |
| Pro | ±15 ms | ±30 ms | 65 ms |

**Custom** sets your own. When notes are close together (fast sixteenths), the windows shrink so a hit can't count for two notes.
**Perform** always judges at **Pro**.

After **5 runs in a row** of the same song or exercise with **95 % Perfect or more** at its goal tempo, the run summary suggests the
next harder preset; after 5 runs **below 60 % Perfect**, the next easier one. **Switch to …** changes it. A run counts when it went at
least once through the whole piece in Practice.

## Lenient or strict pads

- **Lenient**: the same group counts: any crash for a crash, the ride's bow or bell, the snare's head, rim or cross-stick.
- **Strict**: only the written pad and zone (rim, bell, cross-stick).

Songs start lenient and techniques strict; <kbd>Shift+D</kbd> switches it for the kind that is playing.

## Hi-hat, dynamics, ornaments

- **Hi-hat**: whether a hi-hat hit is open, half-open or closed comes from the pedal, and is judged against the notation.
  Half-open needs a one-time calibration: **Settings → MIDI & Mapping → Calibrate pedal**. Move the pedal fully open and closed, play
  the hi-hat closed a few times, then half-open a few times. Until then, half-open counts as open. The hit monitor shows where the
  pedal was at each hi-hat hit.
- **Dynamics**: accents must be clearly louder (at least +25 %) and ghost notes clearly softer (at least −40 %) than the normal hits
  of the same drum in the bar.
- **Flams, drags and buzz rolls**: the grace notes and strokes are checked, but don't count as notes of their own.

## The grade

A Perform run played to the end gets a grade from its **overall score**: timing 70 %, dynamics 15 %, consistency of your normal
hits 10 %, ornaments 5 % (parts the song doesn't have drop out).

| Grade | Overall score |
|---|---|
| **S** | 90 or more, and no missed note |
| **A** | 80 or more |
| **B** | 70 or more |
| **C** | 60 or more |
| **D** | 50 or more |
| **F** | below 50 |

Each grade has its own colour; the letter is always shown. An accuracy bar takes the colour of the grade its percentage would
get (90 % and more: S).

The best grade is kept in the library. Courses need at least an **A** to move on.
