# 9. Roadmap — Windows

> **Windows.** The Mac roadmap built the product; this one ports it. Each
> stage has a contract in `docs/contracts/`, green CI, a handback in
> `docs/handbacks/`, and its own branch merged by the owner.

| Stage | What is built | Done when |
|-------|---------------|-----------|
| 0. Skeleton | Solution, six projects, CI on macOS and Windows, empty WinUI window | Both CI jobs green; the app and the probe are uploaded as artifacts |
| 1. Spec | This folder: the Mac spec with the platform sections rewritten | Every section is marked same-as-Mac or Windows |
| 2. Core: storage, costs, transcription | Schema and migrations, records, `Budgets`, `Pricing`, daily limit, Soniox client, utterance assembly, the recording session over fake audio sources | Ported Mac tests green on macOS and Windows; schema, prices, budgets and Soniox messages match `tests/Golden/` |
| 3. Core: Claude and answers | Client, request encoding, stream decoder, request layout, prompts, question choice, answer coordinator, billing, summary, export | Requests, prompts and the JSON export match `tests/Golden/` byte for byte where the Mac guardrails require it |
| 4. Core: files and search | Formats, pages, map, weight, «reads in full» / «searched», index, page selection | Ported Mac tests green; every fixture gets its expected weight and mode |
| 5. Windows layer | WASAPI microphone and loopback, loudspeakers or headphones, device changes, hotkeys, screenshots, Credential Manager, PDF rendering, `Zmist.Probe` | Builds in CI; pure logic tested; a step-by-step check for a person on Windows is written |
| 6. WinUI app | Every screen of §6.1, the floating panel, the notification-area icon, English and Ukrainian | Builds in CI; the artifact is ready to download |
| 7. README | `README.md` and `README.uk.md` | A new user can download, run the probe, enter keys and make a first call from it |

What only a person on a real Windows computer can confirm, and is therefore
not "done" for any stage above until someone has run it:

- both channels are heard during a real Meet, Zoom and Teams call;
- loudspeaker muting and a device change mid-call;
- hotkeys while another app has the focus, and the floating panel over a
  full-screen slide show;
- screenshots on two monitors with different scaling.

Not in these stages: the work tools (Jira, Confluence, Figma; Mac 1.0 spec
§9 stage 7), the 30-question evaluation tool (`zmist-eval`), signing and
updates (§8.1).

## 9.1 To prove on a prototype first

- Loopback hears the other side in Microsoft Teams (new and classic), Zoom,
  and a browser call (Meet in Chrome and Edge).
- The microphone and loopback start together without silencing each other
  (the Mac's first live run found that its two sources did).
- Ukrainian OCR with the Windows language pack installed and without it.
- `Ctrl+Alt` keys on keyboard layouts where `Ctrl+Alt` is AltGr (for example
  `Ctrl+Alt+E` types `€` on German and Polish layouts).
