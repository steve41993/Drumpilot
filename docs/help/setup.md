# Setting up

> Choose the audio output, connect your kit, map its pads and calibrate the latency, so every hit is judged where you played it.

Open **Settings** (<kbd>Ctrl+5</kbd> or <kbd>Ctrl+,</kbd>).

## Audio output

**Settings → Audio → Audio output.**

- **Driver**: with an audio interface, choose its **ASIO** driver: it has the lowest latency. Without one, the Windows output
  (WASAPI) works too.
- **Sample rate** and **Buffer**: smaller buffers mean less delay; raise the buffer if you hear crackles.
- **Output channels**: where the sound goes (e.g. your headphone output).
- **Test tone** checks that you hear it.
- After a change here, or in the driver's own control panel, the sound of your kit comes back by itself a moment later.

The **Metronome & playback** card sets the click (sound, accent, subdivision, count-in, spoken count-in) and **Play the notated drums
while practising**: off by default, because you play them. The editor and the previews always play the notated drums. Drum sounds
are explained in [Drum sounds](sounds.md).

## Connecting the kit

**Settings → MIDI & Mapping.**

1. Choose the kit's **MIDI input**. The dot turns green when it is connected. Drumpilot opens it by itself at every start.
2. Hit a few pads: the hit monitor shows the note and velocity of each hit.

Some kits only allow one program at a time: close other drum software, or use **Disconnect** here to free the input for it. A
disconnected input stays closed, also at the next start, until you connect it again.

## Mapping the pads

Drumpilot needs to know which note is which drum. The **mapping profile** of the input lists, per drum, the notes your module sends
and the velocity range of your soft and hard hits.

- **New from preset** (in the **…** menu) starts from a preset for Roland, Alesis, Yamaha, EFNOTE or 2box modules, or for a kit set
  to Superior Drummer 3's default MIDI map. Check each pad afterwards: the presets are not tested on every module.
- **Learn all pads** walks through every drum: hit each zone you want counted, softly and hard, then **Next**.
- The **hi-hat** is open or closed by its pedal: the threshold sets where open begins.
- Optional voices (crash 2, china, splash, more toms, cowbell, tambourine, clap) can be added from the **Voices** list.

Mappings can be exported and imported as files.

## Latency

**Settings → Latency.** Your module, the MIDI cable and the audio output each add a few milliseconds. Drumpilot compensates for the
reported audio latency and the MIDI input's latency by default.

- **Calibrate**: play along with the click for a few bars; Drumpilot measures how early or late you are on average and suggests a
  correction.
- **Fine-tune**: if every hit is shown a little early or late, move the manual offset by the same amount.

<div class="tip">Calibrate again after changing the audio driver, the buffer size or the kit.</div>
