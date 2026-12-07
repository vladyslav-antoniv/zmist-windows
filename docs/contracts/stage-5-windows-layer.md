# Stage 5 contract — the Windows layer

Everything that talks to Windows, behind interfaces Core defines, plus the
pure logic around it, in Core so that it is tested on macOS too
(Windows 1.0 spec §2.1 «Capture — Windows», §2.2 «Permissions — Windows»,
§6.2 «Hotkeys», §6.5 «Screenshots — Windows», §8 «Distribution and
security»).

```
 Zmist.Windows (Windows APIs)                         Zmist.Core (pure, tested on macOS)
 ───────────────────────────────────────────          ─────────────────────────────────────────
 WasapiCapture (NAudio) ── microphone   ─┐
 WasapiLoopbackCapture  ── call audio   ─┼─ ICaptureDevice ─▶ DeviceFollowingSource ─▶ IAudioSource ─▶ RecordingSession
 MMNotificationClient   ── default moved ┘   PcmConverter (any format → 16 kHz mono Int16)
 PKEY_AudioEndpoint_FormFactor ───────────── PlaybackRoute.IsLoudspeaker ─▶ RecordingSession (asked per chunk)
 RegisterHotKey (message-only window) ────── KeyCombo, HotkeyTable, HotkeyConflicts, VirtualKeys
 BitBlt + SetWindowDisplayAffinity ───────── ScreenGeometry (monitor under the pointer, DIPs → pixels), PendingImageMaker
 Windows.Data.Pdf ──────────────────────────  IPdfPageRenderer
 Windows.Graphics.Imaging ───────────────────  IImageCodec (async), JpegHeader (size without decoding)
 CredWriteW / CredReadW / CredDeleteW ─────── IKeyVault
 tools/Zmist.Probe: 15 s of both channels, levels per second, optional Soniox text
```

## Types (in the code)

| Mac | C# | Notes |
|-----|----|-------|
| `MicrophoneSource`, `CallAudioSource` | `Zmist.Windows/Audio/WasapiChannel` behind `ICaptureDevice`; `Core/AudioCapture/DeviceFollowingSource` | the restart-once-after-1-s rule of §2.1 lives in Core |
| `PCMConverter` | `Core/AudioCapture/PcmConverter` | own resampler: low-pass, then linear steps; first channel when more than two |
| `CallAudioSource.isLoudspeaker` | `Core/AudioCapture/PlaybackRoute` + `Zmist.Windows/Audio/PlaybackDevice` | form factor → loudspeaker; read again when the device moves |
| `KeyCombo`, `HotkeyTable`, `HotkeyConflicts`, `HotkeyKeyCodes` | `Core/Hotkeys/*` | `Ctrl`, `Alt`, `Shift`, `Win`; Windows virtual-key codes; Windows reserved keys |
| `HotkeyRegistrar` (app) | `Zmist.Windows/Hotkeys/HotkeyRegistrar` | `RegisterHotKey` on a message-only window; a key that fails is reported as taken |
| `ScreenGeometry`, `PendingImageMaker` | `Core/ScreenCapture/*` | Windows coordinates: one virtual screen, y down, per-monitor DPI |
| `ScreenCaptureKitScreenshotter` | `Zmist.Windows/ScreenCapture/GdiScreenshotter` | Zmist's windows marked `WDA_EXCLUDEFROMCAPTURE` for the capture only |
| `ConversationModel.attachImage` | `Core/Transcript/ConversationModel.AttachImageAsync` | saves to `shots\`, an attachment row |
| PDFKit rendering, ImageIO | `Zmist.Windows/Pdf/WindowsPdfRenderer`, `Zmist.Windows/Imaging/WindowsImageCodec` | `IImageCodec` and the extractors become async: WinRT imaging has no synchronous API |
| Keychain vault | `Zmist.Windows/Keys/CredentialVault` | generic credentials `Zmist/<account>`, UTF-8 blob, local-machine persistence |
| `SystemPermissionChecker` (microphone) | `Core/AudioCapture/AudioErrors.FromHResult` + opening the microphone | `E_ACCESSDENIED` → permission missing |

## Tests

| Group | Bug each catches |
|-------|------------------|
| PCM converter (Core) | 48 kHz stereo float not 16 kHz mono; 44.1 kHz drift over many chunks (samples lost or doubled at chunk edges); a click at chunk edges; more than two channels mixed instead of the first; 16-, 24- and 32-bit integer input misread; a tone above 8 kHz folded into the speech band |
| Playback route (Core) | speakers or HDMI taken for headphones; headphones, headset or an unknown form factor taken for loudspeakers |
| Following source (Core) | a default-device change not followed; a failed restart not tried once more after 1 s; a second failure not ending the channel (no banner); a stop during a retry starting capture again; chunks of the old device after the move |
| Echo on a device move (Core) | the microphone not muted after a move from headphones to loudspeakers, or still muted after the move back |
| Hotkeys (Core) | the Mac tests: display order, Teams and Zoom mute keys, the right hand leaves the panel without a key, every letter has a virtual-key code, no two letters share one; Windows reserved keys refused |
| Screen geometry (Core) | the wrong monitor under the pointer with monitors left of or above the primary; a region at 150 % not scaled to physical pixels; a region dragged up-left not normalized; a region past the edge not cut |
| Screenshots in answers (Core) | the Mac tests: one answer carries the screenshot and later ones a mention; a key with nothing to answer keeps it; a failed answer does not count as shown; «Try again» sends it again |
| JPEG header (Core) | a size read wrong from a baseline or progressive JPEG; a file that is not a JPEG read as 0×0 instead of an error |
| HRESULT mapping (Core) | `E_ACCESSDENIED` not shown as the permission screen; a removed device not shown as "no device" |
| Windows (Windows CI only) | a credential not read back, read after delete, or an empty one saved; a page rendered by `Windows.Data.Pdf` with a diagram, boxes or a photo not visual, or plain text or header lines visual; a page image of the wrong long side; transparency turned black; a small image enlarged; garbage taken for an image; the mix format misread; a hotkey held twice not reported as taken |

## Not tested by machines

Live audio, a real device change, a real hotkey press and a real screenshot
need a person at a Windows computer: the handback gives the scenario, with
`Zmist.Probe` for the sound.

## Done when

All Core tests green on macOS and Windows; `Zmist.Windows.Tests` green on
Windows CI; `Zmist.Probe` published as an artifact; each new kind of test
checked by breaking the code.
