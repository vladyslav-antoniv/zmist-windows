# Zmist for Windows 1.0

## Why

The same product as Zmist for Mac, for people whose computer runs Windows.
During a call — a thesis defense, a client meeting, a stand-up — a person is
asked things they have the answer to somewhere in their files. Zmist listens,
shows the conversation as a chat, and on a hotkey answers from those files,
naming the page. It must be fast enough to use mid-sentence, accurate enough to
say out loud, and cheap enough to leave on.

## How this spec relates to the Mac spec

The Mac 1.0 spec (`docs/specs/2026-12-01-zmist-1.0/` in
<https://github.com/vladyslav-antoniv/zmist>) is the source of truth for
behavior. This folder is a copy of it with the **same section numbers**.

- A section or subsection marked **«Same as Zmist for Mac»** is the Mac text
  word for word. It is changed only when the Mac spec changes.
- A section marked **«Windows»** is rewritten for the platform: audio capture
  (§2.1, §2.2), where data and keys live (§5.2, §5.3), the screens' platform
  parts, hotkeys and the floating panel (§6), distribution (§8) and the
  roadmap (§9).
- An **«On Windows»** box inside a Mac section names the Windows technology
  that does the same job as a Mac one the text mentions (PDFKit, Core ML,
  Keychain, `⌘` keys). It never changes what the section says the product
  does.
- Where Windows behaves differently from the Mac, the text says so under
  **«Differs from the Mac»**, with the reason.

## The decisions in a few lines

- **Native, no server.** One C# app on .NET 10 with a WinUI 3 window. The user
  pastes two API keys (Claude, Soniox); they live in Windows Credential
  Manager.
- **Two channels.** The microphone is "me"; the sound of the default playback
  device, captured by WASAPI loopback, is "them". Speakers on the other side
  are not told apart.
- **Two answers.** Quick: Haiku, 1–2 sentences, ~1 s. Detailed: Sonnet by
  default or Opus (chosen per space), points with sources, 5–10 s.
- **Answers come from original pages.** Derived data only finds pages.
- **The cheap model reads a lot, the expensive one reads little and exact.**
  Haiku holds up to 70,000 tokens of material in its cache and names the pages
  that matter. Opus or Sonnet gets about 8 of those pages in the original.
- **Caching only on Haiku.** The detailed model never writes to a cache.
- **Everything that can run on the computer does, once**: text extraction,
  search index, vectors, page rendering.
- **Nothing is generated without a key press.**
- **The user sees the price** of each answer and each conversation.
- **Windows 10 version 2004 or later**, x64 or arm64. Nothing to install: the
  app folder carries .NET and the Windows App SDK.

## Sections

| §  | File                             | What it holds                                              | Status                         |
|----|----------------------------------|------------------------------------------------------------|--------------------------------|
| 1  | `1-product.md`                   | What Zmist does and does not do; glossary                 | Same as Mac; keys and screen sharing adapted |
| 2  | `2-audio-and-transcription.md`   | Capture, permissions, Soniox, reconnects                   | §2.1, §2.2 Windows; §2.3, §2.4 same as Mac |
| 3  | `3-file-core.md`                 | What is made from a file, the pipeline, file modes, search | Same as Mac, with «On Windows» technology notes |
| 4  | `4-answers.md`                   | Quick answer, page selection, detailed answer, caching     | Same as Mac                    |
| 5  | `5-data-and-storage.md`          | Database tables, folders, what leaves the computer         | §5.1 same as Mac; §5.2, §5.3 Windows |
| 6  | `6-ui.md`                        | Screens, hotkeys, edge cases, floating panel, screenshots  | Windows                        |
| 7  | `7-costs-and-limits.md`          | Prices, the cost meter, the daily limit                    | Same as Mac                    |
| 8  | `8-distribution-and-security.md` | Builds, signing, updates, what never enters the repository | Windows                        |
| 9  | `9-roadmap.md`                   | Stages of the Windows build with a "done when" check       | Windows                        |

The work tools (Jira, Confluence, Figma; Mac 1.0 spec §9 stage 7) are not in
the Windows stages yet; §9 says so.
