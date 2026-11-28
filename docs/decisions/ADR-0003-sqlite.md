# ADR-0003: Local SQLite storage, single user

- **Status:** Accepted (2026-10-29)

## Context
The app stores a library of imported/created songs and exercises, practice sessions with per-hit logs, mapping profiles,
courses, goals and settings. Personal use, one user per installation.

## Decision
A single local **SQLite** database (`%LOCALAPPDATA%\Drumpilot\drumpilot.db`) accessed through EF Core with migrations.
Large media (backing audio) live in a `media/` folder next to it and are referenced by path and hash.
The original imported file is stored as a blob, so it can be re-parsed when importers improve.

## Consequences
- No server, so backups are simply a file copy.
- Multiple profiles and cloud sync are deferred to the backlog. The schema keeps a `ProfileId` column to make that easier later.
