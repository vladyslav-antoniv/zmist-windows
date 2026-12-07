# Handback — stage 5, the Windows layer

Branch `stage-5-windows-layer`. Contract: `docs/contracts/stage-5-windows-layer.md`.

## What changed

- **Sound.** The microphone and the loopback of the default playback device
  through WASAPI (NAudio 3), in shared mode, in the device's own format;
  `PcmConverter` makes 16 kHz mono. Each channel follows its default device:
  on a change it restarts on the new one, tries once more after 1 s, then
  ends with the banner. The playback device's form factor decides
  "loudspeakers" (the microphone is muted while the other side sounds), and
  is read again when the device changes.
- **Hotkeys.** The Mac's key table and conflict check with Windows keys;
  `RegisterHotKey` on a message-only window; a key another app holds is
  reported as taken.
- **Screenshots.** The monitor under the pointer, or a dragged region
  converted from effective to physical pixels; Zmist's windows are hidden from
  the capture for that moment only. The screenshot is saved in `shots\` and
  goes into one answer, as on the Mac.
- **PDF pages and images** through `Windows.Data.Pdf` and
  `Windows.Graphics.Imaging`; the image codec and the readers became async.
- **Keys** in Credential Manager as `Zmist/<account>`.
- **`Zmist.Probe`**: 15 s of both channels with a level per second, and Soniox
  text with `--soniox-key`.

## Status, three levels

| Item | Verified by tests | Built on Windows in CI | Run on a real computer |
|------|-------------------|------------------------|------------------------|
| 415 Core tests (converter, following a device, loudspeakers mid-call, hotkeys, geometry, screenshots in answers, JPEG header, audio errors) | yes — macOS and Windows CI | yes | — |
| 22 Windows tests: Credential Manager, `Windows.Data.Pdf` with the visual-page thresholds, the image codec, the mix format, `RegisterHotKey` | yes — Windows CI only | yes | on the CI machine, not a user's |
| Tests go red on broken code | checked for 17 changes in Core (no low-pass, resampler position, channel mix, 24-bit sign, form factor, retry, retry count after a move, moves before start, loudspeakers decided once, Teams key, Alt+F4, region rounding and direction, JPEG tables, access denied, screenshot attachment, stop not waiting for start); the Windows tests were not broken on purpose: they run only on CI | — | — |
| Microphone and loopback capture, a device change mid-call, form factor | no (no sound devices in CI) | yes | **never** |
| A real hotkey press, a real screenshot, hiding Zmist's windows from it | no | yes | **never** |
| `Zmist.Probe` | no | yes, published as an artifact | **never** |

CI: <https://github.com/vladyslav-antoniv/zmist-windows/actions/runs/47843213968> — Windows green at the first run (Core and Windows tests, publish of the app and the probe); the macOS job got no runner from GitHub (capacity) and was cancelled, so macOS is read from the run of this handback.

A stage-3 test, `AStopPressedWhileStartingWaitsForTheStartThenStops`, failed
once in 29 full local runs: it wrote "started" and "stopped" from two
thread-pool continuations, which can swap under load. It now reads the
order from the tasks themselves, and still goes red when «Stop» does not
wait for the start.

## What Vladyslav must check himself

On a Windows 10 (2004 or later) or Windows 11 computer, with headphones and a
second sound device if you have one:

1. Download the artifact `Zmist.Probe-win-x64` from the CI run above, unpack
   it, open a terminal in that folder.
2. Run `.\Zmist.Probe.exe`. During the 15 s: speak; then play a YouTube video
   with a voice. Expected: lines with `me: … voice` while you speak, `them: …
   voice` while the video speaks, `them: no sound delivered` while nothing
   plays. At the end it says "headphones" or "loudspeakers" — check that it
   matches what you use.
3. Turn off Settings › Privacy & security › Microphone › «Let desktop apps
   access your microphone» and run it again. Expected: `Me: cannot start —
   turn on Settings › Privacy & security › Microphone …`. Turn it back on.
4. Run `.\Zmist.Probe.exe --seconds 30` and, in the middle, switch the default
   playback device (for example from speakers to headphones) in the Sound
   settings. Expected: "(the default playback device changed: following it)",
   and `them` keeps showing a voice after the switch.
5. With a Soniox key: `.\Zmist.Probe.exe --soniox-key <key>` while you speak
   and a video plays. Expected: lines `[Me] …` with your words and `[Them] …`
   with the video's. The key is not printed. This costs about 2 × 15 s of
   Soniox time.

## Assumptions

- `BitBlt` from the screen respects `WDA_EXCLUDEFROMCAPTURE` on Windows 10
  2004 and later. It is the documented purpose of that affinity; it has not
  been seen on a real screen yet (stage 6 adds the screenshot buttons).
- GitHub's Windows machines have no sound devices, so live audio is checked
  only by the probe on a real computer.
