# Test data

| Folder | Content | In git? |
|---|---|---|
| `public/` | Synthetic, self-made test files (own work, freely distributable) | yes |
| `private/` | Your own files, e.g. downloaded Guitar Pro tabs (copyrighted) | **no** (git-ignored) |

Tests that need private files must skip themselves when the files are missing.

`public/books/example.dpbook` is a course book (#143, [format](../docs/book-format.md)) made from two starter courses (titles with
"(book)"), for trying **Import book…** and for the tests.
