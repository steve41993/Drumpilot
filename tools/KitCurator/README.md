# KitCurator

Makes Drumpilot's built-in sample kit (`src/Drumpilot.App/Kits/NakedDrums`, #86) from the
[Naked Drums](https://github.com/sfzinstruments/WilkinsonAudio.NakedDrums) SFZ kit by Wilkinson Audio
(SFZ version by kinwie, CC BY 4.0). Windows only (MediaFoundation decodes and encodes FLAC).

1. Clone the kit (≈ 2.5 GB): `git clone https://github.com/sfzinstruments/WilkinsonAudio.NakedDrums.git`
2. Run:

   ```
   dotnet run -c Release --project tools/KitCurator -- "<clone>/Wilkinson Audio/Naked Drums/User/Naked Drums GM.sfz" src/Drumpilot.App/Kits/NakedDrums
   ```

It loads the kit's General MIDI preset (direct and overhead microphones) with `SfzKit`, keeps every velocity layer and two or
three round-robin variants, shortens and fades the tails, levels the kit (loudest peak −1 dBFS; hi-hats and ride a few dB up),
writes 16-bit 44.1 kHz FLAC to `samples/` and a plain `Naked Drums.sfz` on Drumpilot's General MIDI notes. The table at the top of
`Program.cs` sets per key the source key, length, variants and trim. `LICENSE.txt` beside the kit carries the attribution.
