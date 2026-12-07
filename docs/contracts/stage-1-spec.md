# Stage 1 contract — the Windows spec

`docs/specs/2026-12-07-zmist-windows-1.0/` is the Mac 1.0 spec with the same
section numbers. Behavior stays the Mac's; only platform text changes.

| § | Status | What changes |
|---|--------|--------------|
| index | Windows | Why, decisions in a few lines, how this spec relates to the Mac one |
| 1 | Same as Mac | Keys in §1.1 and the screen-sharing line in §1.2 |
| 2 | §2.1, §2.2 Windows; §2.3, §2.4 same | WASAPI microphone and device loopback, loudspeakers by form factor, device changes, microphone access in Settings |
| 3 | Same as Mac | «On Windows» table: the technology for each Mac tool named |
| 4 | Same as Mac | Note: «Mac» means the computer, `⌘M`/`⌘J` are §6.2 keys |
| 5 | §5.1 same; §5.2, §5.3 Windows | `%LOCALAPPDATA%\Zmist`, Credential Manager names, `chunk_vectors` as a plain table |
| 6 | Windows | Notification-area icon, Windows keys, edge cases, floating panel window, §6.5 screenshots (new) |
| 7 | Same as Mac | `Pricing.cs` |
| 8 | Windows | Artifacts from Actions, unsigned, no updates yet |
| 9 | Windows | Stages 0–7 of this port; what only a real computer proves |

Decisions written with it: `2026-12-07-device-loopback.md`,
`2026-12-07-hide-from-screen-capture.md`, `2026-12-07-hotkeys.md`,
`2026-12-07-vectors-without-sqlite-vec.md`, `2026-12-07-deferred.md`.

## Checks (by hand; a spec has no unit tests)

- Every section file starts with its status mark.
- The text marked «same as Zmist for Mac» is the Mac text: `diff` against
  the Mac file shows only the added notes.
- Every «Differs from the Mac» names the reason.

## Done when

The checks above hold and CI stays green.
