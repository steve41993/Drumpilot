# Drumpilot

A free, open-source practice app for electronic drum kits on Windows.

Connect your drum module via MIDI and play along with the notation. Every note shows **live** whether you hit it perfectly, too
early, too late, or not at all, and how hard you hit it. After each run you get detailed statistics, and over time you see your
progress.

![The play view: notes coloured as they are judged](docs/help/images/play-view.png)

## Features
- **Live feedback on the notation:** Perfect, Early ◀, Late ▶, Missed and Wrong. The timing windows are fixed in milliseconds
  for each difficulty, from Easy to Pro, and the latency is calibrated per setup.
- **Two practice types:**
  - *Techniques* (grooves, fills, rudiments) with a BPM goal and a tempo trainer that steps up after clean loops;
  - *Songs*, whose goal is the original tempo.
- **Practice and Perform:**
  - Practice: loops, wait mode, gap click, slow-down.
  - Perform: play it through once and get a grade from F to S, for timing, dynamics, consistency and ornaments.
- **Courses:** paths of exercises that unlock one by one. A starter book comes with the app, and you can import more books or
  make your own courses.
- **Import and export:** Guitar Pro, MusicXML, MIDI and clean PDF drum sheets in; Guitar Pro, MIDI, MusicXML, PDF and print out.
- **Editor:** a step-grid drum editor with ghost notes, accents, flams, rolls, hi-hat open/closed, repeats and endings. You can
  also record from your kit.
- **Sound:**
  - ASIO or Windows audio;
  - a metronome with a spoken count-in;
  - the arrangement played by a SoundFont;
  - backing tracks with time-stretch and optional drum removal;
  - your kit heard through a built-in sample kit, your own SFZ kits or a VST3 drum plug-in.
- **Statistics:** practice days and streaks, accuracy and timing over time, your weak spots, and the worst bars of each run, which
  you can loop.
- **AI assistant (optional):** an MCP server lets an assistant such as Claude Desktop read your library and history and suggest a
  practice routine.

## Download
Get the installer from the [releases](https://github.com/steve41993/Drumpilot/releases). It installs per user, with no
administrator rights and no separate .NET runtime. Your library and settings stay when you upgrade or uninstall.

**You need:**
- Windows 10 or 11 (x64);
- a MIDI drum module or e-kit connected by USB or MIDI;
- for the lowest latency, an ASIO driver (your interface's, or ASIO4ALL).

**F1** in the app opens the help.

## Privacy
Your library, practice history and settings stay on your PC. Drumpilot has no account and no usage tracking of its own. An AI assistant reads them only
if you switch that on. The details are in the [privacy policy](PRIVACY.md).

## Building
Requirements: Windows 10/11 and the .NET 10 SDK.

```powershell
dotnet build Drumpilot.slnx
dotnet test --solution Drumpilot.slnx      # xUnit v3 on Microsoft.Testing.Platform (opt-in in global.json)
dotnet run --project src/Drumpilot.App
```

**Other tools:**
- `tools/installer/build-release.ps1` builds the installer. It needs Inno Setup 6.
- `tools/publish-app.ps1` publishes a Release build to `%LOCALAPPDATA%\Programs\Drumpilot`, with a desktop shortcut.

Package versions are managed centrally in `Directory.Packages.props`. Test files are described in
[testdata/README.md](testdata/README.md).

## Documentation
| Document | Content |
|---|---|
| [docs/help/](docs/help/index.md) | The player's help, as shown in the app |
| [docs/vision.md](docs/vision.md) | Product vision and the record of decisions made |
| [docs/features.md](docs/features.md) | Feature matrix by milestone |
| [docs/architecture.md](docs/architecture.md) | Solution structure, clock and threading model, data model, dependencies |
| [docs/judging.md](docs/judging.md) | How hits are matched and rated (timing windows, dynamics, hi-hat, ornaments) |
| [docs/workflow.md](docs/workflow.md) | How the project is planned and released |
| [docs/dev-mcp.md](docs/dev-mcp.md) | MCP dev tools: drive and inspect the running app during development |
| [docs/mcp-product.md](docs/mcp-product.md) | The MCP server for AI assistants that ships with the app |
| [docs/decisions/](docs/decisions/) | Architecture Decision Records (ADRs) |

Issue numbers (#123) in the docs and in the code refer to the project's own tracker, where the work is planned.

## Contributing
Bug reports and ideas are welcome as [GitHub issues](https://github.com/steve41993/Drumpilot/issues); pull requests are not
accepted. See [CONTRIBUTING.md](CONTRIBUTING.md) for what a good report contains.

## Support Drumpilot
Drumpilot is free and made in spare time. If it helps your drumming, a donation keeps it going. Thank you!

- [Donate with PayPal](https://www.paypal.com/donate?hosted_button_id=BS7WDW28QRGTA)
- [Sponsor on GitHub](https://github.com/sponsors/steve41993)

## Licence
Drumpilot is free software: you can share and change it under the [GNU General Public License, version 3 or later](LICENSE). It comes
with no warranty. The parts it ships keep their own licences: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
