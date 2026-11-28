# Contributing to Drumpilot

Thank you for helping! Drumpilot is a spare-time project, so answers can take a few days.

## Reporting a problem
Open a [GitHub issue](https://github.com/steve41993/Drumpilot/issues) and include:
- what you did, what you expected and what happened;
- the version info: **About → Copy version info** copies the version, Windows, the audio output and the MIDI input;
- your drum module and audio interface, if it is about sound, MIDI or timing.

Please don't attach song files you don't have the rights to share, such as Guitar Pro tabs of commercial songs.

## Ideas
Ideas are welcome as issues too. [docs/vision.md](docs/vision.md) and [docs/features.md](docs/features.md) show what is planned
and what was decided against.

## Pull requests
This GitHub repository is the public copy of each release. Development happens in a separate repository, so a pull request is
read here and then applied there by hand. It shows up in the next release with your name in the commit.

- **Talk first.** Open an issue before larger changes, so we can agree on the approach.
- **Tests:** keep `dotnet test --solution Drumpilot.slnx` green, and add tests for what you change (xUnit v3, Shouldly).
- **Style:** follow `.editorconfig` and the existing code (nullable on, warnings as errors).
- **Docs:** update [docs/features.md](docs/features.md) and, for anything a player sees, the help in [docs/help/](docs/help/) in
  the same change. Use English, short sentences and plain words.
- **Dependencies:** no GPL or AGPL code, and no non-commercial licences for code, models or content
  ([ADR-0006](docs/decisions/ADR-0006-license-policy.md)). Add a new dependency to the table in
  [architecture.md](docs/architecture.md#dependencies) and to [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), then run
  `tools/licenses/Update-ThirdPartyLicenses.ps1` to collect its licence text into `licenses/`.

By contributing you agree that your contribution is licensed under the [GNU General Public License, version 3 or later](LICENSE) (GPL-3.0-or-later).
