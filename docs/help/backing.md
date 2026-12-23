# Backing tracks and the mixer

> Play along with the band of an imported song, or with the real recording; the mixer sets what you hear.

## The band

A song imported from Guitar Pro, MusicXML or MIDI plays its other instruments along (the "band"), with the same sounds as the drums.

## Backing tracks

A recording of the song can play along: in the library's detail panel, **Backing track → Attach audio file…** (MP3, WAV, FLAC, M4A).

- **Align…** puts the song's bars on the recording's waveform: drag a bar line onto the beat, or let **Auto-align** follow the drums.
  The speed can be fine-tuned, and **Reset** starts over. <kbd>Space</kbd> plays, <kbd>T</kbd> taps the beat, <kbd>Ctrl+S</kbd>
  saves, <kbd>Esc</kbd> cancels.
- At a slower practice tempo, the recording is **stretched** without changing its pitch. Preparing it takes a moment: the progress
  shows above the notation, under the tempo and on the mixer's backing strip. If you press Play before it is done, **Getting ready
  to play…** shows over the notes and the song starts by itself: see [Playing and practising](play.md). A muted backing track isn't prepared until you
  unmute it.
- **Play the drumless intro** plays the bars before the drums come in.

### Removing the drums

**Remove drums** makes a version of the recording without its drums, so you play them yourself. Drumpilot uses a built-in model
(Spleeter); for a better result, **Settings → Audio → Recordings & models** can use an HTDemucs file you download yourself. You can
also bring your own drumless file (e.g. from a stem-separation website): the ▾ next to **Remove drums**.

With a drumless version, the mixer has the recording and its drums on separate strips.

## The mixer

**Mixer** (<kbd>Shift+M</kbd>) in the play view, the editor and the alignment page: a strip per channel (metronome, drums, the
recording, the recording's drums, the band and each of its instruments, your kit) with volume, **M**ute and **S**olo.

- The levels and mutes are saved **per song**; solo is for the session. Your **Kit** strip's level is the same for every song.
- With a VST3 drum plug-in, its **Drums** and **Kit** strips set the plug-in's volume. When the song and your kit share one instance
  of the same plug-in, the two strips move together; see [Drum sounds](sounds.md).
- The **Drums** strip starts muted in the play view (you play the drums); a song's own mix keeps what you set. In the editor the
  notated drums always play, and muting **Drums** there mutes them for the editor only.
- In **Perform** the notated drums are silent: you play them.
