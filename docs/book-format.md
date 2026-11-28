# Course book file (`.dpbook`, #143)

A book of courses is one file, a zip archive with the extension `.dpbook` (files with the older extension `.dtbook` import as well). **Import book…** on the Courses page reads it
(`Drumpilot.Data.BookFile`); the starter courses are the built-in book (`StarterLibrary.Book`, [starter-library.md](starter-library.md)).

## Layout

```
book.json
courses/01.json
courses/02.json
…
```

`book.json`:

| Field | Meaning |
|---|---|
| `format` | `1`. A newer format is refused with "this version reads format 1". |
| `id` | The book's own id, e.g. `example.grooves`. Importing a book with the same `id` again **updates** it. `drumpilot.starter` is the built-in book and is refused. |
| `name` | Shown as the book's header. |
| `version` | Whole number. Import says "update from version 1 to 2" for a newer one and asks again for the same or an older one. |
| `description`, `author` | Optional; shown when hovering the book's header and in the import question. |
| `courses` | The course files in their order on the Courses page. |

A course file:

```json
{
  "name": "Rock",
  "description": "What the course is about and what to look out for.",
  "exercises": [
    { "bpmGoal": 100, "song": { "schemaVersion": 1, "song": { … } } }
  ]
}
```

- `exercises` are in the order they unlock; at least one.
- `bpmGoal` is the tempo Perform plays at (20–400 BPM); write the exercise at that tempo (as the starter library does).
- `song` is the exercise as stored in the library (`SongSerializer` JSON with its schema version). Its title names the exercise
  within the book, and its description is the "Look out for" text.

Recordings (backing tracks) are not part of a book. A file that cannot be read is refused as a whole, with the reason (missing
field, wrong value type, an exercise that is not a valid song); nothing is added then. A book may unpack to 64 MB at most.

## Updating and removing

- **Update** (same `id`): exercises are matched by title within the book. A known one gets the new notes and goal and keeps its
  progress (best clean tempo, grade, history); a new one is added. Courses are matched by name: they keep their "unlock anyway"
  steps and get the new description and path; a course the new version no longer has is removed.
- **Remove book** removes the book and its courses. Its exercises stay hidden with their progress (`LibraryItems.BookKey`), so
  importing the book again brings the progress back.

## Writing a book

`BookFile.Write(CourseBook, Stream)` writes the format (the tests use it; exporting your own courses as a book is a follow-up).
`testdata/public/books/example.dpbook` is a small example made from two starter courses.
