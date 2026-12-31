# Workflow

How work is planned, tracked and delivered. Everything relevant is written down **in this repository and in the Gitea issues**;
nothing lives only in someone's head or in an AI assistant's memory.

## Where things live
| What | Where |
|---|---|
| Vision, decisions | [vision.md](vision.md), [decisions/](decisions/) (ADRs) |
| Planned / actual features | [features.md](features.md) (updated in the same commit as the feature) |
| Architecture | [architecture.md](architecture.md) |
| Work packages | Issues in the project's own tracker (Gitea): the #N in the docs and commits |
| Milestones | Milestones in the same tracker, listed [below](#milestones) |
| Board | The roadmap project in the same tracker |
| UI mockups | [mockups/](mockups/) |

## Milestones
| Milestone | Focus |
|---|---|
| M0 Foundations & Spikes | Docs, mockups, solution skeleton, technical spikes (alphaTab, ASIO, MIDI, synth) |
| M1 Notation & Editor | Domain model, app shell, notation rendering, step-grid editor, minimal library storage |
| M2 Audio & Playback | ASIO engine, master clock, metronome, SoundFont drum playback, play view (page mode) |
| M3 MIDI & Judging (MVP) | MIDI input, mapping + learn, judging engine v1, latency calibration, live feedback, session summary |
| M4 Import | Guitar Pro, MusicXML, MIDI import with review |
| M5 Practice Tools | Practice/Perform modes, loop, tempo trainer, wait mode, gap click, horizontal scroll |
| M6 Advanced Judging | Strictness, hi-hat CC, dynamics, ornaments, Perform grading |
| M7 Technique & Courses | Technique/Song types, BPM goals + pass rule, courses, section export, bundled library |
| M8 Statistics & Progress | Persistence of sessions, statistics v2, history, goals and streaks |
| M9 Backing Tracks & Arrangement | Full-arrangement SoundFont playback, backing tracks, time-stretch, mixer |
| M10 Backing Tracks & Transcription | Drum removal for backing tracks (stem separation), drum level in the mix; editor with backing track, mixer, repeats and endings |
| M10.1 Bugfixes | Open bugs fixed before M11: Perform mix, backing track start, mixer strips, loop drift, statistics chart |
| M11 Import & Export | Export to Guitar Pro, MIDI, MusicXML, PDF and print; PDF sheet import; recording from the kit in the editor; audio → notation spike |
| M12 Sound, Kits & MIDI | Mapping presets for drum modules; the kit heard through Drumpilot; multi-sampled kits (one bundled, own SFZ kits); VST3 drum plug-ins inside Drumpilot (spike first) |
| M13 Polish & Release Readiness | First-click and backing-track bugs, version and About, help, logo and splash, free-play metronome, grades and colour-blind feedback, preset suggestion, compact layout, installer, half-open hi-hat, MIDI round-trip spike; a final UI review last |
| M14 Library, Courses, Feedback & MCP | Tag chips, course books (built-in starter book, import), strength bars, MCP product tools (library, courses, practice; tags, exercises, books), AI practice coach, AI cleanup suggestions in the import review |
| M14.1 Performance | Crackles and late hits after 0.1.14: measure the audio thread and the GC, then less garbage while playing (settings cache, idle synth, low-latency GC, allocation-free frames, kit load); also notated drums muted where you practise, clearing an item's history, a clear Delete button |
| M15 Public Release | Open-source release preparation, winget package |
| Backlog | Ideas and future features (all `state/plan`) |

## Labels
| Group | Labels | Rule |
|---|---|---|
| Type | `type/feature`, `type/spike`, `type/design`, `type/docs`, `type/chore`, `type/bug` | exactly one |
| Area | `area/audio`, `area/midi`, `area/notation`, `area/editor`, `area/judging`, `area/ui`, `area/data`, `area/import`, `area/practice`, `area/stats`, `area/ai` | one or more (optional for `type/docs` and `type/chore`) |
| Priority | `priority/high`, `priority/medium`, `priority/low` | exactly one |
| State | `state/open`, `state/plan`, `state/in-progress` | **exactly one while the issue is open, none once it is closed** |

### Issue states
```
state/plan ──(questions answered)──> state/open ──(work starts)──> state/in-progress ──(resolved)──> closed, state label removed
```
- `state/plan`: the issue is under refinement. Open questions are asked as issue comments and must be answered before work starts.
- `state/open`: refined and ready, not started.
- `state/in-progress`: currently being worked on.
- When resolved, the issue is closed and **its state label is removed**.

The project board columns follow the state.

## Branches and commits
- `main` is always in a working state. The planning baseline (docs and mockups) was committed directly to `main`.
- **One branch per milestone**: `milestone/m0-foundations`, `milestone/m1-notation-editor`, …
- **At least one commit per issue.** The commit message references the issue, e.g. `Add judging engine timing windows (#42)`.
- After pushing the commit, the issue is **closed via the API** with a comment linking the commit. Gitea only honours
  `Closes #N` on the default branch, so that keyword alone does not close issues on milestone branches.
- `docs/features.md` and other affected docs are updated in the same commit as the feature.
- **The player help is kept up to date** (owner): `docs/help/*.md` (built into the app's Help, F1) is updated in the same commit as
  every change a player sees or does: a new or changed view, setting, shortcut or behaviour, also a bug fix that changes what to
  expect. A screenshot in `docs/help/images` is retaken with the dev MCP when the view it shows changes. `HelpCoverageTests` fails
  when a registered shortcut is neither on its view's help page nor in [Keyboard shortcuts](help/shortcuts.md).

## Milestone completion
1. All issues of the milestone are closed (or moved, with a comment explaining why). The help topics the milestone touched are read
   through once more against what was delivered (texts, keys, screenshots).
2. A pull request `milestone/… → main` is opened with a summary: delivered features, updated docs, test results, known issues.
   The PR raises the version in `Directory.Build.props` (#172); after the merge, `main` is tagged
   `v<version>` on Gitea. The owner decides the number. Since `1.0.0` it is `major.minor.patch`: fixes raise the patch, new features
   the minor number. Before that it was `0.1.x`, x = the milestone.
3. The owner reviews and merges, with **Rebase then create merge commit**. That puts copies of the branch's commits on `main`, so the
   milestone branch then starts again from `main` (`git fetch`, `git reset --keep origin/main`, `git push --force-with-lease`; first
   put commits made since on top with `git rebase --onto origin/main <last merged commit>`). Merging `main` into the branch instead
   keeps the originals next to their copies, and the next rebase stops with conflicts.
4. Optionally, an installer for hand-picked users (#175): `tools/installer/build-release.ps1 -Upload` (needs Inno Setup 6 and a
   `GITEA_TOKEN`) creates the release `v<version>` on `main` with `Drumpilot-Setup-<version>.exe` as its asset.
5. The public release (#81): `tools/installer/publish-github.ps1` (needs `GITHUB_TOKEN`, and `GITEA_TOKEN` for the notes) puts the
   files of the tag on github.com/steve41993/Drumpilot as one commit "Drumpilot <version>" (author: the owner's GitHub noreply
   address), pushes the tag, and creates the GitHub release with the notes of the Gitea release and the installer. The public
   history is one commit per release: development and its history stay on Gitea. `-DryRun` only builds the commit in
   `%TEMP%\Drumpilot-github`, a repository of its own outside this one. Before it pushes, the script stops unless every commit there
   is a release commit by the noreply address and no commit of the Gitea repository is in it. The Gitea repository itself is
   **never** pushed to GitHub, and no GitHub remote or push mirror is set up for it: `tools/git-hooks/pre-push` (copy it to
   `.git/hooks/` in each clone) refuses any push to github.com. On GitHub, `main` is protected for everyone, admins
   included (no force push, no deletion, linear history; direct pushes stay allowed for the release commits), and only
   collaborators may open pull requests (`pull_request_creation_policy: collaborators_only`); issues are open to everyone. Afterwards the winget manifest is updated (#176).
6. winget (#176): `tools/winget/New-WingetManifest.ps1` writes the manifest of the version (`steve41993.Drumpilot`, schema 1.28: Inno Setup,
   per user, the GitHub release asset and its SHA-256) to `artifacts/winget/manifests/…` and runs `winget validate`. The owner
   submits it as a pull request to microsoft/winget-pkgs (once per release; later `wingetcreate update` can do it). The manifest links `PRIVACY.md` on GitHub as `PrivacyUrl` (#238).

**Privacy policy:** `PRIVACY.md` is public and says what Drumpilot stores, sends and hands to an assistant. A change to any of that
(new stored data, a network access, an assistant tool, a library with telemetry) updates it, with its date, in the same commit.

## Hardware
The owner's audio interface (Behringer UMC) and drum module (Alesis Crimson II) are **disconnected by default**. Anything that needs
them (ASIO measurements, MIDI captures, end-to-end tests) is requested from the owner first. Drumpilot's MIDI input is the
virtual splitter port "Alesis 3" (see #24).

## Verifying UI changes
Use the Drumpilot MCP dev tools ([dev-mcp.md](dev-mcp.md)): `app_restart` after a build, then `run_command`, `wait_until_idle`,
`screenshot` and `get_state`. Attach relevant screenshots to the issue when closing it.
Every screenshot of the app, whatever it is for (issues, docs, help pages, mockup comparisons), is taken with the dev MCP `screenshot`
tool, so it can be regenerated when the UI changes.
Compare every view with its mockup in [docs/mockups](mockups/) before closing the issue; the mockups are the spec
([vision.md](vision.md#ux-principles)).

## Engineering standards
- .NET 10, nullable enabled, warnings as errors in Core projects.
- **xUnit** tests for all logic projects. The judging engine and the timing math need tests covering edge cases.
- Tests never depend on machine load (#125): wait for a condition (`Eventually.True`, a `TaskCompletionSource`, the drum feeder's
  `IsPrepared` / `BufferedFrames`) instead of sleeping a fixed time, and use time limits only as generous guards against a hang (30 s)
  that say what did not happen. Stop the dev app before `dotnet test`: a locked `bin` makes the build step fail.
- Domain logic (`Drumpilot.Core`) has no UI or IO dependencies.
- New dependencies must comply with the license policy ([ADR-0006](decisions/ADR-0006-license-policy.md)) and are listed in
  [architecture.md](architecture.md#dependencies).
