# Library and import

> Everything you practise lives in the library: songs and techniques, imported or written, with your progress.

## The library

- Tabs for **All**, **Songs** and **Techniques**, a search (<kbd>Ctrl+F</kbd>) over title, artist and tags, and a sort order.
- Each row shows the tempo progress, the last accuracy with the difficulty it was played at (`92 % (Normal)`), when you last
  practised and the best grade. The accuracy's bar and the grade have the grade's colour.
- The detail panel on the right edits the type, tags, title and artist (<kbd>F2</kbd> renames), a technique's BPM goal, the backing
  track, and shows your history.
- **Tags** are chips: hover one and click its **×** to remove it. Type in **Add tag…** to add one; it suggests the tags your library
  already has, most used first. <kbd>Enter</kbd> or a click adds it, <kbd>Backspace</kbd> in the empty box removes the last tag.
  Case doesn't matter: *rock* becomes the *Rock* you typed first. The tag chips above the table filter the list.
- <kbd>P</kbd> practises the selected item, <kbd>Shift+P</kbd> performs it, <kbd>Enter</kbd> opens it in the editor,
  <kbd>Del</kbd> removes it (and its backing track, when no other song uses the same recording).
- **Clear history…** in the detail panel starts an item afresh: its runs, best clean tempo and best grade go, and in a course it
  counts as not done again. It asks first. The item itself, its goal, tags and mix stay, and so does your practice time on those
  days in the statistics.

## Importing

**Import file…** or <kbd>Ctrl+O</kbd> opens:

| Format | Notes |
|---|---|
| Guitar Pro (.gp, .gpx, .gp3–.gp5) | The drum track is proposed; sections and repeats come along |
| MusicXML (.musicxml, .xml, .mxl) | Drums by MIDI number or staff line |
| MIDI (.mid) | Choose the grid; ghost notes and accents from the velocity |
| PDF (.pdf) | Clean, computer-drawn drum notation; scans and photos are not supported yet |

The **import review** shows the drum part before it goes into the library:

- the drum track, title, artist, type and tags;
- the **start bar** (empty intros are skipped);
- every sound the file uses, with the drum it becomes: change one if it is wrong, or ignore it. Drumpilot remembers your choices
  for the next import;
- a preview (<kbd>Space</kbd>), and a warning for notes four limbs can hardly play at once;
- **suggestions from your assistant**, if you use one with Drumpilot: it can check the song for tab artifacts (a hi-hat pedal
  written where hand hi-hats are meant, three crashes at once) and list cleanups here. The notes are highlighted in the preview
  (blue sure, orange likely, grey only to check); **Accept** or **Reject** each one, or all at once. Only accepted changes go into
  the song you add.

Then **Add to library** (<kbd>Ctrl+S</kbd>), or **Practise without saving** (<kbd>Ctrl+P</kbd>).

### Watch folders

**Settings → Library → Watch folders**: new and changed files in these folders appear in the library's **To review** list while
Drumpilot runs.

## Exporting

**Export…** in the library saves the selected song (drums only) as **Guitar Pro**, **MIDI**, **MusicXML**, **PDF**, or prints it.
A section of a song can also be saved as a technique of its own: **Export section as technique** in the detail panel.

## Using an AI assistant

An AI assistant on your PC, such as Claude Desktop, can work with Drumpilot. It can look at your library, courses and practice
history, find your weak spots and suggest a practice routine (added as a course of your own if you agree), tag songs, write
exercises, start a book import that you confirm, or send cleanups to the import review. Drumpilot itself calls no AI service: the
assistant talks to a small server that comes with Drumpilot.

1. **Settings → Library → AI assistant**: switch on **Let an AI assistant use Drumpilot**. While it is off, the assistant gets
   nothing.
2. **Copy** the entry shown below the switch and add it to your assistant's configuration. In Claude Desktop: **Settings → Developer
   → Edit Config** opens `claude_desktop_config.json`; put the entry in (merge it into an existing `mcpServers` list), save, and
   restart Claude Desktop. It looks like this, with the folder Drumpilot is installed in:

   ```json
   {
     "mcpServers": {
       "drumpilot": {
         "command": "C:\\Users\\you\\AppData\\Local\\Programs\\Drumpilot\\mcp\\Drumpilot.Mcp.exe"
       }
     }
   }
   ```
3. Ask, for example: *"Look at my last two weeks of practice and make me a 20-minute routine."*

What the assistant reads may go to its provider (for Claude, to Anthropic). The
[privacy policy](https://github.com/steve41993/Drumpilot/blob/main/PRIVACY.md) says what it can see.

The assistant can read your data also while Drumpilot is closed; changes need Drumpilot running. It cannot delete or rename
anything.

## Backups

**Settings → Library → Backup** writes the whole library, your runs and settings into one zip file. **Restore** puts a backup back
(Drumpilot restarts). Drumpilot reminds you in the library when the last backup is old.
