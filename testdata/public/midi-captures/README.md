# Recorded MIDI hit streams

Real hits from the owner's Alesis Crimson II (custom note map), captured with `spikes/midi-timing` on 2026-10-29.
Own playing, free to use as test data, e.g. for the judging engine (#27) and the mapping learn wizard (#26).

| File | API | Content |
|---|---|---|
| `crimson2-winmm-2026-10-29.csv` | WinMM (NAudio.WinMM) | all pads and zones, chokes, hi-hat pedal; ends with snare hits |
| `crimson2-winrt-2026-10-29.csv` | WinRT (Windows.Devices.Midi) | same procedure; contains a steady run of 26 snare hits (~158 ms apart) |

Columns: `port, arrival_ms` (QPC, ms since capture start), `api_ms` (API timestamp), `status` (hex), `data1`, `data2`.
Note-offs are sent as note-on with velocity 0. The module also sends MIDI clock (`F8`) and, when the capture starts,
reset/all-notes-off controllers (CC 121/123) on all channels. Those reset messages are the only traffic on the virtual splitter ports.
