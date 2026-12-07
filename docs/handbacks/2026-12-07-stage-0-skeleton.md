# Handback — stage 0, skeleton

Branch `stage-0-skeleton`. Contract: `docs/contracts/stage-0-skeleton.md`.

## What changed

- A solution with the six projects of the layout in `CLAUDE.md`: `Zmist.Core`
  (net10.0), `Zmist.Windows` (Windows 10 2004+), `Zmist.App` (WinUI 3,
  unpackaged, self-contained, x64 and arm64, ReadyToRun), `Zmist.Probe`
  (placeholder), and two xUnit v3 test projects.
- Shared build rules: nullable, warnings as errors, analyzers, central
  package versions.
- CI: macOS runs the Core tests; Windows runs all tests and publishes three
  artifacts.
- `CLAUDE.md`, the mockups and their README, short READMEs.
- Decisions: `2026-12-07-toolchain.md`, `2026-12-07-dependencies.md`.

## Status, three levels

| Item | Verified by tests | Built on Windows in CI | Run on a real computer |
|------|-------------------|------------------------|------------------------|
| Core isolation (2 tests) | yes — macOS locally and in CI, Windows in CI; each checked by breaking the code | yes | — |
| Windows 10 2004 floor (1 test) | yes — Windows CI; checked by breaking the project file | yes | — |
| Empty WinUI window `Zmist.exe` | no | yes, x64 and arm64 | **never** |
| `Zmist.Probe.exe` placeholder | no | yes, x64 | **never** |

First green run: <https://github.com/vladyslav-antoniv/zmist-windows/actions/runs/47822768101>
(artifacts: `Zmist-win-x64` 83.5 MB, `Zmist-win-arm64` 79.8 MB,
`Zmist.Probe-win-x64` 43.5 MB, zipped).

## What Vladyslav must check himself

1. On a Windows computer: download `Zmist-win-x64` from the run above, unpack,
   run `Zmist.exe`. Expected: SmartScreen warns (the app is not signed); after
   «Run anyway» an empty window titled «Zmist» opens. Nothing is installed.
2. The repository had no `main` branch; see the stage report for how to
   create it so the stage branches can be merged by pull request.

## Assumptions

- `Microsoft.WindowsAppSDK.WinUI` alone (not the metapackage) is enough for a
  self-contained unpackaged app. CI builds it; only a real run proves the
  window starts (item 1).
