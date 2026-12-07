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

## Stage 4

- **Rendering and images behind two interfaces.** The Mac uses PDFKit and
  ImageIO inside Core. Here Core defines `IPdfPageRenderer` (a gray probe and
  a JPEG of a page) and `IImageCodec` (JPEG at a long side, image size);
  `Zmist.Windows` implements them with `Windows.Data.Pdf` and WIC in stage 5.
  Core tests use a small rasterizer and a fake codec.
- **Text boxes as tall as the line.** PDFKit reports a selection by line;
  PdfPig reports tight glyph boxes, which leave the edges of letters behind
  as "ink" after masking, and a page of plain text then looks visual. Each
  word box is widened from 0.3 of the font size below the baseline to one
  font size above it (`PdfPages.LineBox`). The visual-page tests go red
  without it.
- **XML errors are errors.** The Office readers walk the XML node by node; a
  malformed part or a shared string out of range is an `IngestionException`,
  never an empty cell.
- **Vectors filtered before comparing.** Only enabled pages of the asked files
  are compared (see `2026-12-07-vectors-without-sqlite-vec.md`), so a
  switched-off page cannot push a real hit out of the top results.
- **A Mac bug not ported.** The Mac `TextSplitter.split` loops forever when a
  window's only space is its first character (for example 1,799 letters, a
  space, then 2,000 letters, with no punctuation): the first part ends
  before the space, the second window starts with it, the cut lands on that
  first character, and the rest never gets shorter
  (`TextSplitter.swift`, `split(longParagraph:limit:)`). The C# splitter looks for a space
  only after the window's first character
  (`ALongParagraphWithoutSentenceEndsIsCutAndNeverLoopsForever`). This is a
  finding for the Mac.

## Stage 5

- **NAudio for audio, own `LibraryImport` for the rest.** WASAPI is COM with
  threads and device removal: NAudio 3 handles it (`2026-12-07-dependencies.md`).
  Credential Manager, `RegisterHotKey`, GDI capture and display affinity are
  flat Win32 calls, written by hand. PDF rendering and JPEG use WinRT
  (`Windows.Data.Pdf`, `Windows.Graphics.Imaging`), which ships with Windows.
- **The image codec and the readers are async.** WinRT imaging has no
  synchronous API, and the C# rules forbid `.Result`. `IImageCodec.JpegAsync`
  and `IPageExtractor.ExtractAsync` replace the Mac's synchronous calls. The
  size of a stored page image is read from its JPEG header (`JpegHeader`), so
  answers do not decode images.
- **Our own resampler.** WASAPI can convert to 16 kHz itself (`AUTOCONVERTPCM`),
  but its quality is not documented. `PcmConverter` (low-pass, then linear
  steps) is plain code with tests on macOS: no drift over many buffers, no
  folding of sound above 8 kHz into the voice band, the first channel of more
  than two, as on the Mac.
- **Following the default device lives in Core** (`DeviceFollowingSource`):
  the Windows part only opens a device and says when the default moved. The
  retry rule is the Mac's: one more try after 1 s, and a move during that
  wait counts as a fresh restart.
- **Loudspeakers asked for every chunk.** The Mac decides once at «Start».
  Windows 1.0 spec §2.1 follows the playback device, so the recording asks the
  call-audio device each time (a field, not a Windows call).
- **Screenshots hide Zmist's windows by display affinity for the capture only**,
  as Windows 1.0 spec §6.5 says, then restore the previous affinity. The app
  hands over its window handles; nothing enumerates other windows.
- **Windows reserved keys.** The Mac refuses ⌘Q, ⌘W, ⌘Tab and the like. On
  Windows the same check refuses `Ctrl` + C, V, X, Z, Y, A, S, O, N, P, F, W,
  and `Alt+Tab`, `Alt+F4`, `Alt+Space`, `Ctrl+Esc`, `Win+Shift+S`. The call-app
  mute keys are Teams `Ctrl+Shift+M` and Zoom `Alt+A`. No default key is in
  either list (tested).
- **The probe takes the Soniox key on the command line**, as the brief allows,
  keeps it in memory only, and prints no part of it.
