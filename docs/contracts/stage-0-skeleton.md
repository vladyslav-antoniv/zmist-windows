# Stage 0 contract — skeleton

The repository builds end to end before any product code exists: every
project of the layout compiles, both test projects run, and CI publishes a
self-contained app that opens an empty window.

```
 push ─► CI ─┬─ macos-latest ── dotnet test Zmist.Core.Tests
             └─ windows-latest ─ dotnet test Zmist.Core.Tests
                                 dotnet test Zmist.Windows.Tests
                                 dotnet publish Zmist.App  (win-x64, win-arm64; self-contained)
                                 dotnet publish Zmist.Probe (win-x64; self-contained)
                                 upload three artifacts
```

## What exists after this stage

| Item | Shape |
|------|-------|
| `Zmist.sln` | the six projects below, in `src`, `tools`, `tests` folders |
| `global.json` | .NET 10 SDK, `rollForward: latestFeature`; tests on Microsoft.Testing.Platform |
| `Directory.Build.props` | C# 14, nullable, implicit usings, warnings as errors, .NET analyzers, code style enforced in build |
| `Directory.Packages.props` | central versions; each package recorded in `docs/decisions/2026-12-07-dependencies.md` |
| `src/Zmist.Core` | `net10.0` class library, empty |
| `src/Zmist.Windows` | `net10.0-windows10.0.19041.0` class library, empty, minimum Windows 10 version 2004 |
| `src/Zmist.App` | WinUI 3, unpackaged (`WindowsPackageType=None`), self-contained Windows App SDK, x64 and arm64, ReadyToRun on Release publish; one empty window titled «Zmist» |
| `tools/Zmist.Probe` | console app; prints that the probe arrives in stage 5 |
| `tests/Zmist.Core.Tests` | xUnit v3; runs on macOS and Windows |
| `tests/Zmist.Windows.Tests` | xUnit v3; Windows CI is authoritative |
| `docs/design/screens/` | the 27 mockups, copied from the Mac repository unchanged |
| `.gitignore` | build output, secrets, personal data (databases, recordings, screenshots) |

## Tests

| Test | Bug it catches |
|------|----------------|
| `CoreTargetsPlainDotNetSoItRunsOnMacOS` | Core is retargeted to a Windows framework, so the macOS job and the shared logic stop being testable off Windows |
| `CoreReferencesNoWindowsOrPlatformAssembly` | a Windows, WinRT or app assembly leaks into Core, so the platform split stops being real |
| `PlatformLayerStillSupportsWindows10Version2004` | the minimum Windows version of the platform layer moves silently, and Windows 10 users (the reason for device loopback) are cut off |

## Done when

- Both CI jobs are green on the pushed branch.
- The Windows job uploads `Zmist-win-x64`, `Zmist-win-arm64` and
  `Zmist.Probe-win-x64`.
- Opening the window on a real Windows computer is **not** part of this stage:
  nobody has run it yet, and the handback says so.
