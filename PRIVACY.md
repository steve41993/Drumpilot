# Drumpilot privacy policy

Applies to the Drumpilot app for Windows and the assistant (MCP) server that comes with it, from version 1.0.1.
Last changed: 31 December 2026.

## In short

- Your library, practice history and settings stay on your PC. Drumpilot has no account and no server, and its developer receives
  none of your data.
- Drumpilot contains no advertising and no usage tracking of its own, and sends no crash reports.
- An AI assistant can read your Drumpilot data only if you switch that on. It is off by default.

## What Drumpilot stores on your PC

Drumpilot keeps its data in `%LOCALAPPDATA%\Drumpilot`, in your Windows user account:

- **Library:** songs, exercises and courses with their titles, artists, tags and notes, the files you imported, and copies of the
  backing tracks you added.
- **Practice history:** when and what you practised, for how long, at which tempo, your results and grades, your goals, and every
  judged hit with its time, strength and MIDI note.
- **Settings:** your choices in the app, the names of your MIDI and audio devices, drum mappings, latency, window positions, and
  the paths of watch folders and sound libraries.

Drumpilot uses this data to show your library, judge your playing and show your progress. It does not ask for your name, email
address or location. The files are not encrypted by Drumpilot; your Windows account protects them.

Backups and exports are written where you choose. Printing a sheet leaves a PDF in the Windows temporary folder.

## AI assistant (optional)

Under **Settings → Library → AI assistant** you can let an AI assistant, such as Claude Desktop, use Drumpilot. You also have to add
Drumpilot's assistant server to that assistant's configuration yourself.

- **While it is off**, the server gives an assistant none of your library or history.
- **While it is on**, the assistant can read your library (including the notes of songs), courses, practice history, timing
  statistics, and a song open in the import review. It also sees the path of Drumpilot's data folder, which contains your Windows user
  name. It can change tags, add exercises and courses, and suggest imports and corrections that you confirm. It cannot delete songs,
  courses or practice history.
- **Where the data goes:** the server runs on your PC and passes the data only to the assistant you connected. Drumpilot itself calls
  no AI service. The assistant may send what it reads to its provider, for example Anthropic for Claude. That provider's privacy
  policy then applies, including how long it keeps the data.
- **To stop:** switch the setting off. This does not delete what the assistant's provider already received; ask the provider for that.

## Connections to the internet

Drumpilot does not contact any server of its own and does not check for updates. Links in the app, for example to GitHub, PayPal or
the page of a drum-removal model, open in your browser only when you click them. The privacy policies of those sites then apply.
Downloading Drumpilot from GitHub or through winget is covered by GitHub's and Microsoft's policies.

**Drum removal** runs on your PC; your recordings are not uploaded. It uses Microsoft's ONNX Runtime, which by default records
technical diagnostic events in Windows. Windows may send such events to Microsoft, depending on your diagnostic data settings. Drumpilot
turns them off before it loads a model and before each calculation. One event is recorded before Drumpilot can do that: the version
number of ONNX Runtime, when it starts. Versions of Drumpilot before 1.0.1 did not turn the events off.
Microsoft's [privacy statement](https://go.microsoft.com/fwlink/?LinkID=824704) applies to them.

**VST3 plug-ins** you load into Drumpilot are software of other makers, with their own privacy policies.

## How long data is kept, and how to delete it

Drumpilot keeps your data until you delete it. There is no automatic deletion.

- **Practice history of one song or exercise:** choose **Clear history…** for it. Your practice time on those days stays.
- **A song or exercise:** delete it in the library. Its practice runs stay in your history under its title; to remove them too, clear
  its history first.
- **Everything:** close Drumpilot and delete the folder `%LOCALAPPDATA%\Drumpilot`. Uninstalling Drumpilot does not delete this
  folder, so that your library survives a new installation.
- **Backups and exports:** delete the files where you saved them.

## Changes and contact

Changes to this policy are published in this file, with the date above. Its earlier versions stay visible in the file's history.

Questions about privacy: open an issue at <https://github.com/steve41993/Drumpilot/issues>. Issues are public, so please don't include
personal data.
