# Playing and practising

> The play view shows the notation with a cursor, plays the click and the song, and colours every note as you hit it.

![The play view](images/play-view.png)

## Practice and Perform

- **Practice** (<kbd>P</kbd> in the library): loop, slow down, pause, jump around. Every hit is judged at the difficulty you choose.
  The song plays without its notated drums: you play them. To hear them, unmute **Drums** in the mixer (<kbd>Shift+M</kbd>); a
  library song keeps that in its own mix. **Settings → Audio → Play the notated drums while practising** changes the default.
- **Perform** (<kbd>Shift+P</kbd>, or <kbd>P</kbd> in the play view to switch): the whole song at its goal tempo, judged at **Pro**,
  with the notated drums silent, for a **grade**. Hold <kbd>Space</kbd> for a second (or press <kbd>Esc</kbd>) to stop; a stopped
  run is not graded.

## Playing

| Key | What it does |
|---|---|
| <kbd>Space</kbd> | Play; a tap pauses at the bar, holding it finishes the run |
| <kbd>Home</kbd> | Back to the start |
| <kbd>←</kbd> / <kbd>→</kbd> | Previous / next bar (also while playing); a click on a bar goes there |
| <kbd>+</kbd> / <kbd>−</kbd> | Tempo up / down; or type the tempo into the box |
| <kbd>M</kbd> | Metronome on / off |
| <kbd>V</kbd> | Page or scroll mode |
| <kbd>Esc</kbd> | Stop, then back to the library |

**Getting ready to play…** appears over the notes when you press Play and something you would hear isn't ready yet: the audio output,
the backing track (read, or stretched to a new tempo), the drum sounds or a plug-in. It says what it waits for, and the song starts by
itself. **Start now** plays at once; what is missing joins in when it is ready. **Cancel**, <kbd>Esc</kbd> or <kbd>Space</kbd> stops
waiting. If the audio output can't be started, the card says why and leads to the audio settings.

Every note turns **green** (Perfect), **blue** (Early), **orange** (Late) or **red** (Missed); an early note also gets a ◀ before
it and a late one a ▶ after it. A note you hit so far off that it counts as missed stays red and gets the arrow too, in
blue (◀ too early) or orange (▶ too late), so you see which way you were off. A hit on a pad that isn't written shows as a grey mark (Wrong). If the colours are hard to tell
apart, switch on **Colour-blind safe colours** in Settings → Appearance. Hover a note for its offset in milliseconds. The
counters at the top add up the run.

**How hard you played**: at the right end of the row you are playing, every hit gets a thin line at its drum's height in the staff.
The harder the hit, the longer the line (velocity 0–127); it has the colour of its rating (grey for a wrong pad). Like a level meter,
the line then shrinks until it is gone, within one and a half seconds for the hardest hit; the next hit on that drum sets it again.
Nothing is drawn where you haven't played. In scroll mode the lines sit at the right edge of the view.

The lines also show while nothing plays (before you start, paused, in the count-in), in the accent colour because nothing is judged
yet: hit each pad and check that its line is the drum you meant. A pad your mapping doesn't know shows grey on the middle line.

## Loops

- Drag over bars, or set the start and end at the cursor with <kbd>A</kbd> and <kbd>B</kbd>.
- <kbd>L</kbd> loops the section the cursor is in; <kbd>Shift+L</kbd> the next section.
- The loop menu holds the same choices.

## Tempo trainer

<kbd>T</kbd> switches it on: after a number of **clean** loop rounds (no miss, no wrong pad, enough Perfect) the tempo steps up, up
to the goal; optionally it steps down after a failed round. The settings are in its menu.

## Wait mode

<kbd>W</kbd>: the song waits at each note or chord until you hit its pads, then goes on. Good for learning a new pattern.

## Gap click

<kbd>G</kbd>: the click drops out for some bars (a pattern, at random, or more and more while you stay in time), so you learn to keep
the tempo yourself.

## More

- **Difficulty** (<kbd>D</kbd>): Easy, Normal, Hard, Pro or your own windows. See [Judging and grades](judging.md).
- **Pads** (<kbd>Shift+D</kbd>): lenient or strict.
- **Hide score** (<kbd>S</kbd>): only the coloured notes, no counters or summary.
- **Mixer** (<kbd>Shift+M</kbd>): see [Backing tracks and the mixer](backing.md).
- **Pop out** (<kbd>Ctrl+Shift+O</kbd>): the play view in its own window, e.g. on a second screen.
- After a run, the **summary** shows how it went: see [Statistics](statistics.md).

## The metronome on its own

**Metronome** in the sidebar (<kbd>Ctrl+6</kbd>) is a click without a song: tempo, time signature, subdivision and an accent on
the first beat; <kbd>Space</kbd> starts and stops it, <kbd>T</kbd> taps the tempo, <kbd>+</kbd> / <kbd>−</kbd> change it. The tempo
counts the beat note of the time signature (in 6/8, eighths). It keeps its settings, plays with the metronome's sounds and volume,
and stops when a song starts.
