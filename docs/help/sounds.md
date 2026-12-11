# Drum sounds

> Choose what the song's drums and your own hits sound like: the built-in kit, a SoundFont, your own sample kit or a VST3 drum plug-in.

**Settings → Audio → Sound libraries → Song drum sounds → Change…**, and for your own hits **Your kit's sounds → Change…**

| Choice | What it is |
|---|---|
| **Naked Drums (built in)** | A recorded acoustic kit with several velocity layers and variations, the default |
| **SoundFont** | The synthesizer with the SoundFont chosen above it (Sonivox built in, or your own .sf2 / .sf3) |
| **Sample kit (.sfz)…** | Your own multi-sampled kit in SFZ format, e.g. a free kit from the web |
| **VST3 instrument** | A drum plug-in installed on your PC, e.g. Superior Drummer |

The song's drums and your kit each have their own choice; your kit starts with **Same as the song's drums**. Drums a kit has no
sound for (cowbell, clap …) come from the SoundFont.

## Hearing your kit through Drumpilot

**Hear the kit through Drumpilot** plays a sound for every hit of your kit, on the same clock as the click and the song: no MIDI
splitter or second program is needed. Turn your module's own sound down. The **Kit** strip of the mixer sets its volume.
After a change of the audio output (on the Audio tab or in the driver's own control panel) the sound comes back by itself a moment
later.

## VST3 drum plug-ins

- **Change… → VST3 instrument** lists the plug-ins in the standard VST3 folder.
- **Plug-in window** opens the plug-in's own window: choose its kit and sound there. Drumpilot keeps your choice when you close
  the window.
- Keep the plug-in on **your module's MIDI map**, as when you play it on its own: your hits reach it unchanged (velocity, hi-hat
  pedal, cymbal grabs), and the song's drums are sent on your module's notes from your mapping profile. If your kit is set to
  Superior Drummer 3's default map, use its mapping preset: **Settings → MIDI & Mapping → … → New from preset → Superior Drummer 3**.
- The mixer's **Drums** and **Kit** strips set the volume of what they play.
- The same plug-in for the song and your kit runs **once** by default: then the Drums and Kit volumes are one, and moving either
  moves both. Tick **A second plug-in instance for your kit** for independent volumes (and a kit of its own in its window); the
  plug-in then needs its memory and load time twice.
- Big plug-ins need memory (Superior Drummer about 1 GB) and a few seconds to load. With your kit heard through Drumpilot, the
  start screen says when the plug-in loads, and Drumpilot opens once it is ready.

<div class="tip">If a plug-in or kit cannot be loaded, Drumpilot says why and the built-in sounds play instead.</div>
