# CLAUDE.md

Zmist for Windows is a native Windows meeting assistant. It listens to a call,
shows the conversation as a chat, and answers from the user's own files on two
hotkeys: a quick answer (~1 s, Claude Haiku) and a detailed one (5–10 s, Claude
Opus or Sonnet). C# on .NET 10, WinUI 3 (Windows App SDK), Windows 10 version
2004 or later. No server: the app talks to Soniox and to the Claude API
directly, with the user's own keys.

It is a separate product line from Zmist for Mac
(<https://github.com/vladyslav-antoniv/zmist>). This repository holds no macOS
code, and the Mac repository holds no Windows code. **Behavior is the same as
on the Mac; only the platform layer differs.**

The owner is Vladyslav. Talk to him in Ukrainian. Everything in the repository —
code, comments, docs, commit messages, PR text — is in English.

## Where truth lives

- **Zmist for Mac is the reference for behavior.** Its 1.0 spec, its decisions
  and its tests say what the product does. A difference from the Mac is either
  a platform necessity written down in this repository's spec, or a bug.
- `docs/specs/` — **canonical decisions** for this repository. Architecture,
  scope and plan change only through a spec, in the same PR as the code when
  possible.
  - `2026-12-07-zmist-windows-1.0/` — the Windows 1.0 spec. Open `index.md`
    first. Sections that are not about the platform are the Mac text word for
    word, marked «same as Zmist for Mac».
- `tests/Golden/` — **what the Mac produces, byte for byte**: requests,
  prompts, prices, budgets, Soniox messages, the JSON export and the database
  schema, generated from the Mac code. Its README says how to regenerate them.
  A C# test that compares against a golden file is how "the same as the Mac"
  is checked, not by reading.
- `docs/design/` — **what it looks like.** A mockup of every screen in
  `screens/`. Look at the mockup before building a screen. The spec decides
  behavior; where the two differ the spec wins, and the difference is a
  finding.
- `docs/contracts/` — one file per stage: the types, how they fit, and the
  tests that must exist, each with the bug it catches.
- `docs/decisions/` — choices made without the owner, for review. Every NuGet
  package has an entry there with its reason and license.
- `docs/handbacks/` — one note per stage: what changed, what is verified and
  how, and what the owner must check himself.
- **A spec is a folder**: `index.md` plus one file per top-level section, named
  by its number (`3-file-core.md` is §3). `index.md` stays short.
- **Section numbers are identifiers, not an order.** They match the Mac spec
  and never change. A new section takes the next free number; a removed one
  keeps its heading with a one-line pointer.
- **A spec reference is copied, not remembered.** Write the spec name and the
  first words of the heading next to the number:
  `Windows 1.0 spec §3.5 «File modes»`. `spec §3` with no spec named is not a
  reference.

## Core guardrails (never violate)

These are the foundation of the product. Each one needs a test that goes red if
it regresses. They are the Mac guardrails; a test ported from the Mac keeps its
meaning.

- **An answer is written from original pages only.** The model sees the real
  page text and, for visual pages, the real image. The map, image descriptions
  and vectors exist only to *find* pages. Never answer from a summary. The one
  exception: the quick model reads the description of an image instead of the
  image (1.0 spec §4.1 «Quick answer»).
- **No cache writes on Opus or Sonnet. Ever.** A request to the detailed model
  carries no `cache_control`. A test fails if `usage` of a detailed answer shows
  one cache-write token. Caching exists only on Haiku.
- **A Haiku request stays under 100,000 input tokens**, cache reads included —
  above that the price is 5×. The «reads in full» budget is 70,000 tokens.
- **The quick-answer and page-selection requests share a byte-identical
  prefix.** The task goes last, after the cache breakpoints. A change to the
  shared prefix is a change to both.
- **Nothing is generated without a key press.** Zmist only listens until the
  user asks. Pre-generation is off by default.
- **Audio is never stored.** Only text reaches the database.
- **Every utterance is written to the database as it arrives**, not at the end
  of the call. A crash loses at most the last second.
- **A failed answer never stops the recording.**
- **Unknown ≠ zero.** A failed token count, price lookup or search is an error
  the user sees, never a silent `0` or an empty result.
- **All numbers live in one place.** Model prices in `Pricing.cs`; budgets,
  answer lengths and image sizes in `Budgets.cs`. No magic numbers in code.
- **Every outside service sits behind an interface**: `ISpeechProvider`,
  `IAnswerProvider`, `IEmbedder`. Tests use fakes and never spend money or
  touch the network.
- **The diagnostic log carries no conversation text, no file names and no
  keys** — ids, sizes and timings only.

## Security guardrails (never violate)

- **API keys and tokens live only in Windows Credential Manager** (generic
  credentials). Never in a file, a log, a crash report, a URL or a test
  fixture. Tests use made-up keys.
- **Never commit**: a code-signing certificate (`.pfx`), a database, a
  recording, a screenshot from a real call, or anyone's course or work files.
  `.gitignore` covers the usual paths; check `git status` before every commit
  anyway.
- **No behavior the Mac does not have, silently.** A Windows-only option (for
  example hiding Zmist windows from screen capture) is described in
  `docs/decisions` as an option for the owner and stays off.

## How we build with Claude

1. **Contract first.** No implementation until the contract exists in
   `docs/contracts/`: the interfaces or type signatures, the data shapes, and
   the test intent as test names or plain sentences.
2. **Three gears for decisions.**
   - *Hard stop* — a paid service, behavior that differs from the Mac, or a
     blocked push or install: ask the owner.
   - *Recommend and proceed* — everything else that shapes a contract: state
     the choice and the alternative, do it, write it in `docs/decisions`.
   - *Just do it* — mechanical, or one sensible answer.
3. **Port, do not reinvent.** Where the Mac logic applies, port it and its
   tests one to one. Read the Swift source before writing the C#.
4. **Honest status, three levels.** Work happens on a Mac, so the Windows
   parts are compiled and tested only in CI. Every claim says which level it
   has reached: *verified by tests*, *built on Windows in CI*, or *never run on
   a real computer*. "Works" is never written about code that only compiled.
5. **Keep review cheap.** Small diffs, one concern each. Every stage ends with
   a handback note: what changed, why, and the 1–2 things Vladyslav must
   verify himself. Flag every assumption.
6. **Plain language, everywhere.** Write for a B2-English reader who does not
   know the codebase. Flows and architecture: an ASCII diagram first, then
   tight prose.
7. **Right altitude.** One responsibility per file; ~200 lines is a smell.
   Pages and windows are thin: layout and bindings only. Logic lives in
   `Zmist.Core`; the Windows APIs live in `Zmist.Windows` behind interfaces
   Core defines.
8. **Code reads itself.** Comments: default none. Only for a non-obvious *why*,
   a constraint or a gotcha — never to narrate the next line.
9. **No AI attribution, no staleness traps.** No co-author trailers, no
   "Generated with" footers, no "Claude did X" anywhere. No status sections
   someone must remember to update; derive state from git and the code.

## C# rules

- Nullable reference types on, warnings are errors, .NET analyzers on
  (`Directory.Build.props`). No `!` null-forgiving and no `.Result` / `.Wait()`
  outside tests.
- Async all the way: every long operation takes a `CancellationToken` and
  honors it. Streams of events (audio chunks, transcript tokens, answer tokens)
  are `IAsyncEnumerable<T>` or `System.Threading.Channels`.
- Shared mutable state has one owner (a single consumer of a channel, or one
  lock around a small object). UI state is touched only on the UI thread
  (`DispatcherQueue`).
- Errors are typed and carry what the user needs to act: what failed and what
  to do. `catch` only what is understood; let the rest through.
- Windows APIs come first; a NuGet package only when it is clearly safer than
  our own interop. Versions are pinned in `Directory.Packages.props`; a new
  package is recorded in `docs/decisions` with its reason and license.
- UI strings live in `.resw` resources: English (`en-US`) base, Ukrainian
  (`uk-UA`).

## Names

The test: a reader sees only the call line, not the body, and can say what it
does and to what.

- A method is a verb plus its object: `SelectPagesAsync(question)`,
  `WarmQuickCacheAsync()`, not `Handle()`, `Process()`, `Run()`.
- Two to four words. Longer usually means two jobs — split it.
- A type says what it holds or does: `PageSelector`, `CostMeter`. `Manager`,
  `Helper`, `Handler`, `Utils` alone say nothing.
- Names follow the Mac where the concept is the same (`UtteranceAssembler`,
  `RequestGuard`, `ThinkingPolicy`), so a reader can find the Swift original.
- Terms the spec defines are used exactly: *space*, *conversation*, *material*,
  *page*, *visual page*, *map*, *quick answer*, *detailed answer*
  (1.0 spec §1.4 «Glossary»).

## Testing doctrine

The goal is a suite that **fails if the logic is wrong**, not a green suite.

- Assert outcomes and invariants, not "a fake was called".
- Before writing a test, name the bug it would catch, and name the test after
  it. If you can't name the bug, don't write the test.
- A new test is checked by breaking the code: it must go red, then green again.
- Never weaken a test to make it pass. A red test is a finding.
- Guardrails first: each one above has a test.
- Mac tests are ported one to one where the logic is the same; the C# test
  keeps the Swift test's meaning.
- No real network in tests: no Claude API, no Soniox. Fakes only.

## Findings: real ones only

A finding is a claim about the code. Name the trigger — concrete inputs or
state and the wrong output that follows. No trigger, no finding. Refuted → say
it was wrong and drop it. Still standing → restate the trigger and hold.

## Layout

```
Zmist.sln
global.json                  .NET 10 SDK, rollForward latestFeature; xUnit runs on Microsoft.Testing.Platform
Directory.Build.props        nullable, warnings as errors, analyzers, language version
Directory.Packages.props     every package version, in one place
src/Zmist.Core/              net10.0, no Windows APIs: transcription protocol, utterances,
                             Claude client, prompts, answers, files, search, costs, storage, export
src/Zmist.Windows/           net10.0-windows10.0.19041.0: WASAPI audio, global hotkeys,
                             screenshots, Credential Manager, PDF page rendering, permissions
src/Zmist.App/               WinUI 3 app: unpackaged, self-contained, x64 and arm64
tools/Zmist.Probe/           console sound probe: 15 s of microphone + loopback, levels per channel
tests/Zmist.Core.Tests/      xUnit v3; runs on macOS and Windows
tests/Zmist.Windows.Tests/   xUnit v3; pure logic of the platform layer; authoritative on Windows CI
tests/Golden/                files produced by the Mac implementation
docs/specs/                  canonical decisions
docs/contracts/              one contract per stage
docs/decisions/              choices made without the owner, for review
docs/handbacks/              one note per stage
docs/design/screens/         mockups of every screen
.github/workflows/ci.yml     macOS: Core tests; Windows: build, all tests, publish artifacts
```

Modules appear when a stage needs them, not before.

## Commands

From a clean clone, in the repository root. On macOS only `Zmist.Core` and its
tests build natively; the Windows projects need Windows (or CI).

```
dotnet test tests/Zmist.Core.Tests                                   # macOS or Windows
dotnet test tests/Zmist.Windows.Tests                                # Windows
dotnet publish src/Zmist.App/Zmist.App.csproj -c Release -r win-x64 -p:Platform=x64 -o out/Zmist-win-x64
dotnet publish tools/Zmist.Probe/Zmist.Probe.csproj -c Release -r win-x64 --self-contained -o out/Zmist.Probe-win-x64
```

On macOS, `Zmist.Windows`, its tests and `Zmist.Probe` can be cross-compiled to
catch errors early (`-p:EnableWindowsTargeting=true`). That is a quick check,
not a Windows build: only CI on `windows-latest` counts.

**CI is the only Windows compiler.** After a push, read the result without a
token (the repository is public):

```
curl -s https://api.github.com/repos/vladyslav-antoniv/zmist-windows/commits/<sha>/check-runs
```

`conclusion` says pass or fail; `output.annotations_url` lists compiler errors
with file and line. Poll at most once every 2 minutes.

## Process & git

- **This is a personal repository.** Commits are authored by Vladyslav's
  personal GitHub account (`users.noreply.github.com`), never the work one. The
  identity is set in this clone's own `.git/config`; before the first commit in
  a new clone run `git config user.email` and stop if it is not the personal
  address.
- Work happens in stages, each on its own branch (`stage-0-skeleton`,
  `stage-1-spec`, …). A stage: contract → code and tests → green CI → handback
  → push. Changes reach `main` only through a pull request the owner merges.
- Never force-push. Never push to `main`.
- Commit messages: imperative, plain English, say what and why. No trailers.
- A PR that changes behavior changes the spec in the same PR.
- A new dependency, a new outside service or a new permission prompt is named
  in the PR text under its own heading.
- The Mac repository is read-only from here. To run its code (for example to
  regenerate golden files), work on a copy outside both repositories.
