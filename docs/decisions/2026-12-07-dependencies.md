# NuGet dependencies

Every package referenced by a project, with the reason and the license. The
versions are pinned in `Directory.Packages.props`; this file explains them. A
package not listed here must not be in `Directory.Packages.props`.

Windows APIs come first; a package is added only where it is clearly safer
than our own interop.

| Package | Version | Used by | Why | License |
|---------|---------|---------|-----|---------|
| `Microsoft.WindowsAppSDK.WinUI` | 2.7.0 | `Zmist.App` | WinUI 3 itself: controls, XAML compiler, windowing. Brings `Foundation`, `InteractiveExperiences`, `Base` and `Microsoft.Web.WebView2` as its own dependencies (WebView2 is not used for any UI). Latest stable on 2026-12-07 (released 2026-11-17). | Microsoft Software License Terms for the Windows App SDK (proprietary; §3 allows redistributing the files the package places next to the app, self-contained included). License acceptance is required by the package. |
| `Microsoft.Windows.SDK.BuildTools` | 10.0.28000.3231 | `Zmist.App` | Windows SDK build tools (metadata, MakePri, MIDL) so the app builds without a Visual Studio install. Latest stable. | Microsoft Windows SDK license (<https://aka.ms/WinSDKLicenseURL>), build-time only, nothing redistributed. |
| `Microsoft.Windows.SDK.BuildTools.MSIX` | 1.7.261201100 | `Zmist.App` | The Windows App SDK 1.8 release notes ask for an explicit reference when a component package is used on its own; it holds the resource (PRI) build tasks. Latest stable. | Microsoft Windows SDK license (`sdk_license.txt` in the package), build-time only. |
| `Microsoft.Data.Sqlite` | 11.0.0 | `Zmist.Core` | The SQLite client from the .NET team: the database (Windows 1.0 spec §5.1). Brings SQLitePCLRaw 3.0.5 and its bundled `e_sqlite3`, which has FTS5 with the trigram tokenizer. Latest stable. | MIT (SQLitePCLRaw: Apache-2.0; SQLite: public domain) |
| `NAudio.Wasapi` | 3.3.0 | `Zmist.Windows` | WASAPI capture of the microphone and loopback of the playback device, device enumeration, default-device notifications (`IMMNotificationClient`) and the endpoint form factor (Windows 1.0 spec §2.1). A maintained library instead of our own COM interop for audio, as the brief asks. Version 3 uses source-generated COM, has `WasapiRecorder` (its old loopback class is obsolete) and survives device removal without crashing the capture thread (its issue #672). Brings `NAudio.Core` 3.3.0 (MIT). Latest stable (2026-10-19). | MIT |
| `PdfPig` | 0.1.16 | `Zmist.Core`, `Zmist.Core.Tests` | Reads PDF text, word positions and the media box (Windows 1.0 spec §3, step 3 and the text boxes of §3.4). `Windows.Data.Pdf` renders pages but gives no text. Managed, no native code, runs on macOS for the tests; the tests also use its writer to build PDFs. Latest stable. | Apache-2.0 |
| `xunit.v3.mtp-v2` | 4.0.4 | both test projects | xUnit v3 with Microsoft.Testing.Platform v2, the package the current xUnit template uses. Latest stable. | Apache-2.0 |

## Rejected

- `Microsoft.Windows.CsWin32` (0.3.371): generates Win32 interop. Still 0.x and
  depends on preview metadata packages; the few flat Win32 calls Zmist needs
  (Credential Manager, `RegisterHotKey`, GDI, display affinity) are written by
  hand with `LibraryImport` in `Zmist.Windows/Interop`, and checked on
  Windows CI.

- `Microsoft.WindowsAppSDK` (the metapackage): brings AI, ML, Widgets and
  Search components Zmist does not use. See
  `2026-12-07-toolchain.md` «Component package».
- `xunit` 2.x: in maintenance; v3 is current.
