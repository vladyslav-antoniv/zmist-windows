# Design reference

What the app should look like and why. The spec in `docs/specs/` decides
behavior; this folder shows it. Where they differ, the spec wins — and the
difference is a finding to report.

## Files

- `screens/NN-name.png` — one mockup per screen, in the order a person meets
  them. Look at the image before building a screen.
- The full design document the mockups come from (`plan-uk.html`, in
  Ukrainian) lives in the Mac repository, `docs/design/plan-uk.html`. It is not
  copied here.

## Screens

| File                         | Spec §6.1 screen (Mac and Windows 1.0) |
|------------------------------|----------------------------|
| `01-first-launch.png`        | 1 First launch             |
| `02-permission-missing.png`  | 2 Permission missing       |
| `03-spaces-main.png`         | 3 Spaces (main)            |
| `04-space-settings.png`      | 4 Space settings           |
| `05-new-conversation.png`    | 5 New conversation         |
| `06-during-call.png`         | 6 During a call            |
| `07-answers.png`             | 7 Answers                  |
| `08-screenshot.png`          | 8 Screenshot               |
| `09-file-mid-call.png`       | 9 File mid-call            |
| `10-floating-panel.png`      | 10 Floating panel          |
| `11-problems.png`            | 11 Something went wrong    |
| `12-daily-limit.png`         | 12 Daily limit             |
| `13-after-call.png`          | 13 After the call          |
| `14-history.png`             | 14 History                 |
| `15-costs.png`               | 15 Costs                   |
| `16-menu-bar.png`            | 16 Menu bar                |
| `17-settings.png`            | 17 Settings                |
| `18-materials-empty.png`     | 18 Materials — empty       |
| `19-materials-processing.png`| 19 Materials — processing  |
| `20-materials-ready.png`     | 20 Materials — ready       |
| `21-file-pages.png`          | 21 File — pages            |
| `22-file-map.png`            | 22 File — map              |
| `23-paste-text.png`          | 23 Paste text              |
| `24-answer-with-sources.png` | 7 Answers, with source chips |
| `25-source-preview.png`      | 24 Source preview          |
| `26-answer-inspector.png`    | 25 How the answer was built |
| `27-drop-into-chat.png`      | 9 File mid-call, the drop  |

## How to read the mockups

- They are drawn in HTML, in Ukrainian, at a narrow panel width, for the Mac.
  Build native WinUI 3: the system font (Segoe UI Variable), system controls,
  light and dark theme. Match the structure, the wording and the order of
  elements — not the pixels.
- Screen 16 shows the macOS menu bar. On Windows it is the icon in the
  notification area (Windows 1.0 spec §6).
- The Ukrainian strings in the mockups are the Ukrainian localization. English
  is the base language; translate them plainly.
- Red numbered circles on some mockups are callouts for the explanation in the
  plan. They are not part of the UI.
- One accent color: red `#E8251A`, used for the recording dot, the label of an
  answer card, links and the "on" state of a switch. Everything else is
  near-black text on white or light gray, with rounded cards.
- In the chat the user's utterances are on the right in a dark bubble; the
  other side is on the left in a light one.

## Known differences from the mockups

Same as Zmist for Mac. The spec wins (see the top of this file). These controls
are drawn in the mockups but not built, on purpose:

| Mockup | What it shows | What Zmist does | Why |
|--------|---------------|-----------------|-----|
| Screens 4, 7 | «Відповідати на "Zmist…"» — answer when someone says the app's name | Not built; no switch | Guardrail «Nothing is generated without a key press» (`CLAUDE.md`, 1.0 spec §1.2) |
| Screen 4 | «Готувати відповідь заздалегідь» switched on | No switch. The `spaces.pregenerate` column exists, is off and is read by nothing; a test keeps it that way | Same guardrail. The switch appears only when a spec describes what it may generate and when |
| Screen 5 | A picked file with its weight («12 слайдів · 9 тис.») before recording starts | The card says the file joins when recording starts; its weight appears after that | The file belongs to the conversation, which exists only from the start (1.0 spec §3.9) |
| Screen 13 | The summary is there when the call ends | A «Write summary» button and the summary key (Ctrl+Alt+E); the summary is written only then | Guardrail «Nothing is generated without a key press» |
| Screen 14 | Chips «Продовжити · Копіювати · JSON · Видалити» under the list | A row opens the conversation (typed questions work there); its context menu has Open, JSON, Delete. Recording into an old conversation again is not built | Native desktop pattern; continuing a recording needs a spec for how two recordings join |

