# Drumpilot MCP server: product tools (#69)

The Drumpilot MCP server (`src/Drumpilot.Mcp`) also gives an AI assistant (Claude Desktop, Claude Code, …) access to the
player's own practice data: it can look at the library, the courses and the practice history, and make a few changes. The same
server carries the dev tools ([dev-mcp.md](dev-mcp.md)); the coach (#70) builds on these tools.

```
Assistant ──stdio──> Drumpilot.Mcp ──read-only──> drumpilot.db            (reads: also while the app is closed)
                                     ──named pipe "Drumpilot.Product.v1.<hash of the data folder>"──> the running app (writes)
```

## Which library
The data folder is, in this order:
1. `DRUMPILOT_DATA_DIR` in the server's environment,
2. the clean test profile of a dev app this server started (`app_start`), while it runs, so development never touches a real library,
3. the player's own: `%LOCALAPPDATA%\Drumpilot`.

Every list says which folder it read (`dataFolder`).

## Safety
- **The player's switch (#195):** nothing works until the player turns on **Settings → Library → AI assistant** (`assistantEnabled` in
  the data folder's `settings.json`, off by default). Every read tool checks it, and so does the app's bridge for every write; while it
  is off they answer "The AI assistant is switched off in Drumpilot …". The clean test profile of a dev app this server started
  needs no switch.
- **Reads** open the database with `Mode=ReadOnly`: a read tool cannot change anything, and it works while the app is closed.
- **Writes** go to the running app over the product bridge, which is in every build (Debug and Release). The pipe belongs to the
  current Windows user and to the data folder. A change goes through the library like one made in the app.
- An assistant can only: replace an item's tags, add a technique exercise, add a course of the player's own (#70), start a book
  import (**the player confirms it in the app**). It cannot delete, rename or change notes of existing items, and it never sees files outside the library.

## Tools
| Tool | What it does |
|---|---|
| `library_list(type?, tag?, search?, includeCourseExercises?)` | Songs and exercises: tags, goal tempo, best clean tempo, best grade, last practised, last accuracy and difficulty, runs, practice days. Book exercises only when asked |
| `library_item(itemId, bars?)` | One item: practice values, pass rule, strictness, description, sections, instruments, the courses it is in, and its bars as step-grid text |
| `library_tags()` | The tags with how many items carry them |
| `courses_list()` | Courses by book, each exercise with its state (Done / Current / Locked), goal, best clean tempo, best grade |
| `practice_history(days?, itemId?, limit?)` | Stored runs, newest first: tempo, difficulty, mode, completed, accuracy, counts, mean offset and spread, grade |
| `practice_days(days?)` | Minutes per day, total, current streak, the items practised most |
| `practice_weak_spots(days?)` | #70: per instrument the Perfect share, early, late, missed and wrong, mean timing and its tendency (rushes / drags at 8 ms), worst first; the same per tempo band (20 notes or more); the items with the lowest last accuracy (`WeakSpots`) |
| `library_set_tags(itemId, tags)` | Replaces an item's tags (app running) |
| `exercise_create(title, bpmGoal, grid, description?, tags?, passRuns?, passAccuracy?, passMaxMissed?)` | Adds a technique exercise from step-grid text (app running) |
| `course_create(name, steps, description?)` | #70: a routine as a course in **My courses**: steps in order, each `{itemId}` or a new exercise `{title, bpmGoal, grid, description}`; all checked before anything is added (app running) |
| `import_review_read(fromBar?, toBar?)` | #128: the song in the open import review, 32 bars at a time (notes with offset, instrument, zone, dynamic, articulation; step grid), bar count, start bar, sections (app running) |
| `import_suggest(suggestions)` | #128: cleanups for the open review: `{bar, offset, instrument, to?, articulation?, remove?, reason, confidence}`; below 0.5 a flag only. The review highlights and lists them; the player accepts or rejects each (app running) |
| `book_import(path)` | Imports a course book (`.dpbook`); the app shows what it holds and asks the player (app running) |

### The practice coach (#70)
The coach is the assistant itself. The server offers the prompt **`practice_coach(goal?, minutes?)`** (in Claude Desktop: the
"+" menu → Drumpilot → practice_coach). It tells the assistant to read the data first (`practice_weak_spots`, `practice_days`,
`practice_history`, `library_item`), name the weak spots with their numbers, plan 3–5 short exercises (the player's own first, new
ones as step grids), **show the plan and ask** before it adds anything with `course_create`, and explain how to practise it (Practice
with the tempo trainer, then Perform; an A passes and opens the next exercise). Example: "my snare rushes at fast tempos, build me a
10-minute routine".

## Import cleanup (#128)
The prompt **`import_cleanup`** walks the assistant through it while a file is open in **Import file…**: read every bar with
`import_review_read`, look for patterns over many bars (a hi-hat pedal on the subdivisions between hand hi-hats, three or more
crash-family cymbals at once, an open hi-hat that should be closed; crash + ride together only as a flag), and send them with
`import_suggest`. The app itself never calls an AI service; nothing changes until the player accepts a suggestion. Watch-folder
imports are not touched.

## Step-grid text
`library_item` shows bars and `exercise_create` takes them in the same form (`DrumGrid`), 4/4 only:

```
HiHat: x-x-x-x- x-x-x-x- | x-x-x-x- x-x-o---
Snare: ----X--- ----g--- | ----x--- ----x---
Kick:  x------- x-x----- | x------- x-x-x---
Sticking: R-L-R-L- R-L-R-L-
```
One line per instrument (`HiHat`, `HiHatPedal`, `Snare`, `Kick`, `Kick2`, `Tom1`–`Tom4`, `FloorTom`, `Crash1`, `Crash2`, `Ride`,
`China`, `Splash`, `Cowbell`, …), bars separated by `|`, one character per step (16 = 16ths, 12 = 8th triplets, 24, 32, 48; spaces
only group). `x` note, `X` accent, `g` ghost, `f` flam, `F` accented flam, `d` drag, `z` buzz, `o` open hi-hat, `c` cross-stick,
`b` ride bell, `-` rest. An exercise is written at its goal tempo; practice starts at 60 BPM and climbs (#56).

## Setup for an assistant
The installer puts the server next to the app (#195): `<install folder>\mcp\Drumpilot.Mcp.exe`, one self-contained file
(`tools/installer/Publish-Win64.ps1` publishes it compressed, ≈ 40 MB). **Settings → Library → AI assistant** switches it on and shows
the entry for the assistant's configuration with the real path and a **Copy** button, e.g. for Claude Desktop's
`claude_desktop_config.json` (Settings → Developer → Edit Config, then restart Claude Desktop):

```json
{ "mcpServers": { "drumpilot": { "command": "C:\\Users\\<you>\\AppData\\Local\\Programs\\Drumpilot\\mcp\\Drumpilot.Mcp.exe" } } }
```

The installed server's dev tools do not work: they need a Drumpilot checkout and say so. For development, `tools/publish-mcp.ps1`
publishes the server from the repository to `.tools/drumpilot-mcp` (`.mcp.json`); against your own library it needs the switch too.
