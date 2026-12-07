# Hiding Zmist from screen sharing — an option for the owner

**Not turned on.** This is the owner's decision; Zmist behaves as on the Mac
until he makes it.

Windows 10 version 2004 and later can exclude a window from every screen
capture, screen sharing included: `SetWindowDisplayAffinity(hwnd,
WDA_EXCLUDEFROMCAPTURE)`. The window stays visible on the user's own screen;
in a Teams, Zoom or Meet screen share it is not there.

| Option | For | Against |
|--------|-----|---------|
| Off, as on the Mac (current) | Same behavior on both platforms; nothing hidden from the other side | The user must share a window, not the screen, or the other side sees Zmist |
| A Settings switch «Hide Zmist from screen sharing», off by default | The user can share the whole screen | Windows only; behavior the Mac cannot match; hiding an assistant from the other side may be unwelcome in an exam or an interview |
| Always on | Simplest for the user | Same as above, without a choice |

**What Zmist does use:** for the fraction of a second of its *own* screenshot
(Windows 1.0 spec §6.5), Zmist marks its windows excluded and unmarks them
right after, so that the screenshot does not show Zmist — the Mac's
«whole screen without its own panel». A screen share running at that moment
misses Zmist's windows for that moment only.
