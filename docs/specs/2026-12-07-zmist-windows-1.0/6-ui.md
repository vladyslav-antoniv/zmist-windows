# 6. UI — Windows

> **Windows.** The screens, their order and their wording are the Mac's
> (Mac 1.0 spec, `6-ui.md`); what changes is the platform around them: the
> notification-area icon instead of the menu bar, Windows keys, the Settings
> pages Windows has, the floating panel's window, and how a screenshot is
> taken (§6.5, new).

Zmist lives in a narrow window next to the meeting window; every screen is
designed for that width. WinUI 3 with the system font and controls, light and
dark theme following Windows. UI strings: English base, Ukrainian
localization (`.resw`).

## 6.1 Screens

| #  | Screen                    | Purpose                                                                 |
|----|---------------------------|-------------------------------------------------------------------------|
| 1  | First launch              | Microphone access, two API keys with a "Check" button, first space      |
| 2  | Permission missing        | Says the microphone is off for desktop apps and opens Settings › Privacy & security › Microphone |
| 3  | Spaces (main)             | Icon + name + gear. Row → new conversation; gear → space settings       |
| 4  | Space settings            | Icon, name, description, "about me", materials, model, switches, duplicate, delete |
| 5  | New conversation          | Topic, "add to this conversation", start; past conversations below      |
| 6  | During a call             | Live chat, cost meter, input field, a row of call buttons, «…» menu     |
| 7  | Answers                   | Quick and detailed cards with source chips                              |
| 8  | Screenshot                | Thumbnail attached to the next answer                                   |
| 9  | File mid-call             | Drop zone, file card with state                                         |
| 10 | Floating panel            | A prompter over a full-screen presentation: the question and the words to say (§6.4) |
| 11 | Something went wrong      | One banner in the chat per problem; recording continues                 |
| 12 | Daily limit               | "Double it?" banner with consequences                                   |
| 13 | After the call            | Summary on request (`Ctrl+Alt+E` or the button); "Copy conversation", "Copy with Zmist's answers", JSON; the conversation's files with "Into the space" |
| 14 | History                   | Conversations of the space with search; open, JSON, delete              |
| 15 | Costs                     | Four rows: transcription, quick, detailed, file preparation             |
| 16 | Notification-area icon    | Recording state, stop, screenshot, floating panel, settings, show Zmist, quit (the Mac's menu bar) |
| 17 | Settings                  | Keys, hotkey hands, daily limit, JSON format, screenshots, privacy      |
| 18 | Materials — empty         | Drop zone, "Add files", "Paste text", formats line                      |
| 19 | Materials — processing    | Step named in plain words, cancel, preparation cost                     |
| 20 | Materials — ready         | «Reads in full» meter, mode and switch per file, price of one question  |
| 21 | File — pages              | What the models see: page type, weight, description (edit, redo), page switch |
| 22 | File — map                | The map; "Refresh map"                                                  |
| 23 | Paste text                | Name, text, live weight                                                 |
| 24 | Source preview            | The original page with the quote highlighted; Close or Esc              |
| 25 | How the answer was built  | Each step with time, tokens and price, from `usage_log`; Close or Esc   |

The notification-area icon is always there while Zmist runs; while recording
it shows a red dot. Closing the main window does not quit Zmist and does not
stop a recording; «Quit» in the icon's menu does, after it ends the
conversation.

## 6.2 Hotkeys

| Action            | Right hand      | Left hand        |
|-------------------|-----------------|------------------|
| Quick answer      | `Ctrl+M`        | `Alt+S`          |
| Detailed answer   | `Ctrl+J`        | `Alt+F`          |
| Full screenshot   | `Ctrl+K`        | `Alt+D`          |
| Region screenshot | `Ctrl+Shift+K`  | `Alt+Shift+D`    |
| Floating panel    | —               | `Ctrl+Alt+F`     |
| Summary           | —               | `Ctrl+Alt+E`     |

These defaults are for the owner to review
(`docs/decisions/2026-12-07-hotkeys.md`). They follow the Mac's layout: `⌘`
becomes `Ctrl`, `⌥` becomes `Alt`, `⌃⌥` becomes `Ctrl+Alt`. One modifier and
neighbouring letters: "screenshot, then detailed" is `Ctrl+K Ctrl+J` or
`Alt+D Alt+F`. Global keys are registered with `RegisterHotKey`. Answer and
screenshot keys are taken from other apps only while Zmist records
(`Ctrl+M`, `Ctrl+J` downloads in a browser, `Ctrl+K` links, and `Alt+F`, which
opens the File menu in many apps, are theirs the rest of the time); the
floating panel and summary keys are always on. A key another app already
holds cannot be registered: Settings shows that key as taken and the action
keeps its button.

In the window: `Ctrl+R` record, `Ctrl+N` new conversation, `Ctrl+L` input
field, `Enter` / `Ctrl+Enter` typed question, `Ctrl+V` paste, `Esc` stop the
answer, `Ctrl+O` add files, `Ctrl+F` search, `Ctrl+E` export, `Ctrl+,`
settings.

**Every key is also a button.** Keys only speed things up; the mouse reaches
everything in the window:

| Action                                | Button in the window                                          |
|---------------------------------------|---------------------------------------------------------------|
| Quick answer, detailed answer         | Row of icons above the input field, while recording           |
| Full screenshot, region screenshot    | The same row                                                  |
| Floating panel                        | The same row (also in the notification-area icon's menu)      |
| Summary                               | «Write summary» on the after-call card                        |
| Export JSON                           | «Export JSON» on the after-call card; «…» menu after the call |
| Stop answers (`Esc`)                  | «…» menu of the conversation                                  |
| Detailed answer to typed text (`Ctrl+Enter`) | «…» menu of the conversation                           |
| Stop recording                        | «Stop» in the title bar while recording                       |
| Settings                              | Gear in the title bar of every screen                         |

Each button's tooltip names the action and its keys for the hands setting
chosen; with no key for that setting, only the action.

A setting picks "both hands", "right" or "left"; a change applies at once,
without a relaunch. Every key can be changed; conflicts are checked.
`Ctrl+Shift+M` (Teams: mute) and `Alt+A` (Zoom: mute) are avoided.

## 6.3 Edge cases

| Situation                              | The user sees                              | Zmist does                                             |
|----------------------------------------|--------------------------------------------|---------------------------------------------------------|
| Internet drops mid-call                | "No internet" banner; «Try again» on the card | Keeps 60 s of audio and resends; answers off         |
| Soniox drops                           | Nothing, or a short banner                 | Reconnects; completes the open utterance                |
| Key invalid or balance empty           | Banner with a link to fix it               | Recording continues, answers off                        |
| Model overloaded                       | "Try again" and "Answer with Sonnet"       | One automatic retry                                     |
| Other side silent for 30 s             | Hint to check sound and the app            | Checks whether the playback device played anything     |
| No headphones                          | Advice if utterances double                | Mutes the microphone while the other side sounds (§2.1) |
| Key pressed with no question           | Answer to the last line of real length, or a prompt | Rules of §4.1                                  |
| Detailed while quick is streaming      | Both in one card                           | Quick finishes; detailed appears below                  |
| Question while a file is processing    | "File still preparing" mark                | Answers from the raw text                               |
| Same file twice                        | "Already in this space"                    | Processes nothing                                       |
| File cannot be opened                  | Reason and advice on the row               | Other files continue                                    |
| Sharing the whole screen               | Reminder once: share a window              | —                                                       |
| Call longer than 5 hours               | Nothing                                    | Opens a new Soniox stream                               |
| Window closed while recording          | Red dot on the notification-area icon      | Recording continues                                     |
| Computer sleeps or the lid closes      | Conversation saved up to that moment       | Stops recording, closes streams                         |
| Microphone gone after a device change  | "The microphone stopped. Press Stop and start again." | One more try after 1 s (§2.1)                |
| Playback device gone after a change    | "The call audio stopped. Press Stop and start again." | One more try after 1 s (§2.1)                |
| «Stop» while «Start» still runs        | Recording until the start ends             | Then stops; nothing stays open (§2.3)                   |
| Crash                                  | "Restore conversation?" on launch          | Utterances are already in the database                  |
| Daily limit reached                    | "Double it?" banner                        | "No" → silent until tomorrow, recording continues       |
| A hotkey is held by another app        | The key shows as taken in Settings         | The action keeps its button                             |

The Mac row «Update available» has no Windows counterpart yet: there is no
update channel (§8.1).

## 6.4 Floating panel

A prompter over a full-screen presentation: the user reads the words to say
without leaving the slides.

```
 ┌ Zmist ──────────────────────────── × ┐
 │ Яке живлення у цієї схеми?           │  ← the question, one grey line
 │ Схема живиться від дванадцяти        │  ← the words to say, one step
 │ вольт від мережі.                    │    larger than body text
 └──────────────────────────────────────┘
```

- **What it shows.** Same as Zmist for Mac: the question the latest answer
  was given to (before any answer, the line a hotkey would answer now), in
  one line. Under it the words to say: the latest answer's `SAY:` part, or
  its main part until that part is written (§4.1 «Quick answer», §4.3
  «Detailed answer»), without page tags, with no line limit, updated while
  the answer streams. When nothing is recorded it says "Not recording";
  there is no "Recording" line.
- **Size.** 420 effective pixels wide at first. The height grows with the
  text up to 40% of the screen's working area; longer text scrolls. It never
  shrinks by itself: a size the user chose stays until longer text needs more
  room.
- **Place.** It moves by a drag anywhere on it and can be resized. Size and
  place are kept between launches; a saved place on no connected screen
  opens in the top-right corner of the primary screen.
- **Always on top, never in the way.** A topmost window
  (`HWND_TOPMOST`) that never takes the keyboard focus (`WS_EX_NOACTIVATE`),
  is not in the taskbar or Alt+Tab (`WS_EX_TOOLWINDOW`), and does not hide
  when Zmist is not the active app. It stays above a full-screen PowerPoint
  slide show or browser.
- **Open and close.** Its key (§6.2), the call buttons or the
  notification-area icon show and hide it. Closed by its own ×, it shows
  again on the next press.
- **Differs from the Mac.** The Mac panel is on every Space. A Windows window
  belongs to one virtual desktop, and Windows has no public API to pin a
  window to all of them, so the panel stays on the desktop where it was
  opened.

## 6.5 Screenshots — Windows (new)

The Mac 1.0 spec describes screenshots in §1.1 and screen 8; this section
says how Windows takes them.

- **Full screenshot** — the monitor under the mouse pointer, the whole
  monitor, at its own resolution.
- **Region screenshot** — a transparent overlay on the monitor under the
  pointer; the user drags a rectangle; Esc closes the overlay and stops no
  answer.
- **Without Zmist's own windows.** As on the Mac, the screenshot does not
  show Zmist's window or the floating panel. For the moment of the capture
  Zmist's own windows are marked `WDA_EXCLUDEFROMCAPTURE`, and the mark is
  removed right after. They stay visible to the user the whole time. A
  screen share running at that moment does not show them for that fraction
  of a second.
- **Several monitors and DPI.** Each monitor is captured in its own pixels.
  The rectangle of a region is converted from the overlay's effective pixels
  to the monitor's physical pixels by its own DPI scale; this geometry is a
  pure function with tests (`Zmist.Core`).
- **No permission** is needed on Windows (§2.2).
- The image is taken only when its answer's request goes, sent at most
  `Budgets.imageLongSidePixels` on the long side, and stored in `shots\`
  (§5.2) — same as Zmist for Mac.
