# UI mockups

Wireframes of the main screens, created before implementation (issue: *UI mockups*, milestone M0).
They show layout and behaviour, not final visuals. Yellow numbered callouts are explained in the caption strip of each image.

| # | Screen | Image | Main issues |
|---|---|---|---|
| 01 | Play view, page mode (Practice) | [01-play-page.png](01-play-page.png) | play view, live feedback, practice tools |
| 02 | Play view, scroll mode | [02-play-scroll.png](02-play-scroll.png) | horizontal scroll mode |
| 03 | Perform mode (dark theme) | [03-perform.png](03-perform.png) | Practice vs Perform |
| 04 | Session summary | [04-session-summary.png](04-session-summary.png) | session summary v1/v2, Perform grading |
| 05 | Library | [05-library.png](05-library.png) | library UI, app shell |
| 06 | Technique courses | [06-courses.png](06-courses.png) | courses with unlocks, pass rule |
| 07 | Import review | [07-import-review.png](07-import-review.png) | import pipeline, import review UI |
| 08 | Devices & mapping (learn wizard) | [08-devices-mapping.png](08-devices-mapping.png) | ASIO/MIDI settings, mapping profiles, learn wizard |
| 09 | Latency calibration | [09-latency-calibration.png](09-latency-calibration.png) | latency calibration |
| 10 | Step-grid editor | [10-editor.png](10-editor.png) | editor milestone M1 |
| 11 | Statistics history | [11-statistics.png](11-statistics.png) | history charts, goals & streaks |

Colours follow [judging.md](../judging.md#ratings): Perfect green, Early blue, Late orange, Missed red, Wrong dark grey (vivid since #29); the cursor is blue.

## Regenerating
Sources live in [src/](src/): `mockup.css` (shared styles), `staff.js` (minimal drum-staff renderer), one HTML file per screen
(fixed 1440×900). Render with headless Edge or Chrome, e.g.:

```powershell
& "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" --headless=new --disable-gpu --hide-scrollbars `
  --force-device-scale-factor=1 --window-size=1440,900 --virtual-time-budget=3000 `
  --screenshot=docs\mockups\01-play-page.png "file:///$($PWD.Path -replace '\\', '/')/docs/mockups/src/01-play-page.html"
```

## Logo (#170)

`logo/logo-options.svg`: the three sketches (A drum and sticks, B note on the beat, C hits on the grid) at 96, 32 and 16 px in both themes. The owner chose **B**; `logo/drumpilot-logo.svg` is the mark alone.
