# Toolchain and project setup

Decided without the owner, for review.

## .NET 10 SDK, C# 14

.NET 10 is the current LTS release (support until November 2028). .NET 11 is
out (November 2026) but is STS; the owner chose .NET 10. `global.json` pins
the 10.0.100 feature band with `rollForward: latestFeature`, so any 10.0 SDK
of band 100 or later builds the repository. The SDK used to write stage 0 was
10.0.404.

## Minimum Windows: Windows 10 version 2004 (build 19041)

`Zmist.Windows`, `Zmist.App` and `Zmist.Probe` target
`net10.0-windows10.0.19041.0` and set `SupportedOSPlatformVersion` to the same
version.

- Windows 10 builds older than 2004 are out of Microsoft support.
- Device loopback (the call audio) works on every Windows 10 and 11 build, so
  nothing in the product needs Windows 11.
- The analyzer then flags any call to an API newer than 19041, so a Windows
  11-only call cannot slip in without a guard.

Alternative: Windows 10 1809 (17763), the Windows App SDK floor. Rejected:
nobody in the target audience runs it, and it would widen what must be tested.

## WinUI 3 app: unpackaged, self-contained, ReadyToRun

- **Unpackaged** (`WindowsPackageType=None`): the app runs from a folder, with
  no MSIX install and no certificate. This is the simplest way for the owner to
  try a build from Actions. Cost: no package identity (no Store, no automatic
  updates through App Installer). Packaging can be added later without code
  changes.
- **Self-contained Windows App SDK and .NET**: nothing to install before the
  first run. Cost: a larger folder.
- **ReadyToRun on Release publish**: the main assembly is precompiled, so the
  app starts faster. Speed is the owner's first priority.
- **x64 and arm64** are both published.
- **Single-file EXE**: not used. It extracts to a temporary folder on first
  launch, which makes the first start slower and leaves files behind.

## Component package instead of the Windows App SDK metapackage

`Zmist.App` references `Microsoft.WindowsAppSDK.WinUI`, not
`Microsoft.WindowsAppSDK`. The metapackage also brings the AI, ML (ONNX
Runtime), Widgets and Search components, none of which Zmist uses; in a
self-contained app they would all be copied into the output. The component
packages are a supported way to consume the SDK since 1.8 (Windows App SDK 1.8
release notes, «NuGet Metapackage»), and the release notes advise an explicit
`Microsoft.Windows.SDK.BuildTools.MSIX` reference with standalone component
packages. If a later stage needs another component (for example
`Microsoft.WindowsAppSDK.Foundation` APIs directly), it is added on its own.

## xUnit v3 on Microsoft.Testing.Platform

Test projects use `xunit.v3.mtp-v2`, the package the current xUnit template
generates. `global.json` selects Microsoft.Testing.Platform for `dotnet test`
(the .NET 10 way). Test projects are executables; they need no VSTest
packages.

## Analyzers

`AnalysisLevel=latest` with the default analysis mode, code style enforced in
the build, and every warning an error. A stricter mode (`latest-recommended`)
can be turned on once the code exists, as its own change.
