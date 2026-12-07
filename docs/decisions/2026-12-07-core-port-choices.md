# Core port: choices made in stage 2

Decided without the owner, for review. None changes behavior.

## Swift actors → `SerialExecutor`

The Mac keeps the state of a Soniox session, a speech stream, a recording and
the transcript recorder in Swift actors: one caller at a time, and an `await`
inside lets the next call in. C# has no actor; a lock cannot be held across an
`await`, and a `SemaphoreSlim` would block those re-entrant calls.

`Concurrency/SerialExecutor` runs work on an exclusive task scheduler: one
piece at a time, and continuations come back to it, so the C# classes keep the
Mac's structure line by line. Rule that comes with it: no
`ConfigureAwait(false)` inside such a class.

Alternative: rewrite each actor as a single loop reading a channel of
commands. Rejected: a different structure from the Mac for every class, harder
to compare with the Swift original.

## The database: one connection, serialized

`AppDatabase` keeps one SQLite connection and lets one caller in at a time, a
transaction per write — the Mac's GRDB `DatabaseQueue` (the Mac uses a pool on
disk). Zmist's writes are small (one utterance, one usage row); serial access
removes every locking question. Dates are written as GRDB writes them
(`yyyy-MM-dd HH:mm:ss.fff`, UTC).

## Settings in a JSON file

The Mac keeps settings as one JSON value in `UserDefaults`. Windows keeps the
same JSON, with the same keys, in `%LOCALAPPDATA%\Zmist\settings.json`,
written to a temporary file and moved into place.

## Day boundaries by time zone

The Mac's daily limit runs midnight to midnight in the user's `Calendar`;
Windows uses the local `TimeZoneInfo`, so the same thing.

## `Microsoft.Data.Sqlite` 11.0.0

The SQLite client. Its bundled SQLite (SQLitePCLRaw `e_sqlite3` 3.0.5)
includes FTS5 with the trigram tokenizer the word index needs; the trigram
test passes on macOS and Windows. Listed in `2026-12-07-dependencies.md`.

## A banner when the call audio stops

The Mac shows "The microphone stopped" when the microphone gives up and
nothing for the call audio. Windows 1.0 spec §2.1 asks for a banner for both,
so `RecordingProblem.CallAudioStopped` exists; its text arrives with the app.

## Stage 3

- **`HttpClient` behind `IHttpTransport`.** The Mac's `URLSession` transport
  becomes `HttpClientTransport`; a network failure is
  `HttpUnreachableException`, which the client turns into
  `ClaudeError.Unreachable`, the error its one retry understands.
- **`ReadingMode` instead of `FileMode`.** The Mac's `FileMode` (reads in
  full / searched) clashes with `System.IO.FileMode` in every C# file that
  touches files. Same values, same stored strings.
- **View models in Core, not in the app.** As on the Mac,
  `RecordingController` and `ConversationModel` live in Core, so their tests
  (the key-press guardrail among them) run on macOS. They keep state behind a
  lock and raise `Changed`; the WinUI pages move that to the UI thread.
- **Export labels are passed in.** The Mac reads "Me", "Typed question" and
  the rest from its string catalog inside Core; here the app passes them in
  its language (`MessageLabels`), English by default.
