# 1. Product

> **Same as Zmist for Mac** — Mac 1.0 spec, `1-product.md`, word for word,
> except the lines marked *(Windows…)*: the keys in §1.1 and the
> screen-sharing line in §1.2.

## 1.1 What Zmist does

- **Listens.** Microphone and call audio as two channels; live text appears as
  a chat — the user on the right, the other side on the left.
- **Answers quickly.** `Ctrl+M` or `Alt+S`: one or two sentences in about a
  second. *(Windows: keys of §6.2.)*
- **Answers in detail.** `Ctrl+J` or `Alt+F`: a conclusion and 3–5 points with
  the file and page of each, in 5–10 seconds. *(Windows: keys of §6.2.)*
- **Answers typed questions.** `Enter` quick, `Ctrl+Enter` detailed. Works
  without a call. *(Windows: keys of §6.2.)*
- **Sees the screen.** A screenshot of the whole screen without its own panel,
  or of a region; a pasted image works too. A screenshot only attaches itself;
  the answer is a separate key.
- **Knows the user's materials.** Spaces hold files and text; a file can be
  dropped into the chat mid-call.
- **Counts money.** A meter in the chat, a cost breakdown, a daily limit.
- **Keeps.** Conversation history with search, a summary after the call when
  the user asks for it, copy and JSON export.
- **Reads work tools.** Jira, Confluence and Figma through MCP, read-only,
  switched on per space.

## 1.2 What Zmist does not do

- It does not store audio.
- It does not tell remote speakers apart.
- It does not answer on its own, without a key press.
- It does not hide from screen sharing. *(Windows.)* Windows can exclude a
  window from capture (`SetWindowDisplayAffinity` with
  `WDA_EXCLUDEFROMCAPTURE`, Windows 10 version 2004 and later), but the Mac
  cannot, and hiding is the owner's decision
  (`docs/decisions/2026-12-07-hide-from-screen-capture.md`). Until he decides,
  Zmist behaves as on the Mac: it tells the user to share a window, not the
  screen. Zmist's own screenshot (§6.5) is not screen sharing.
- It does not join the call as a bot.

## 1.3 Spaces

A space is a container like a project: a name, an icon, a description that
works as an instruction, an "about me here" text, materials, the detailed
model, the name the chat gives the other side, and switches.

The detailed model is Sonnet 5.5 for a new space. Opus 5.5 can be chosen
instead; the space settings say that it thinks before it answers (it
cannot answer without thinking), which takes longer and is billed, and
that its tokens cost twice Sonnet's. There are none on first launch; the user
is offered to create one. A conversation belongs to a space and can have
materials of its own, local to that conversation.

The name for the other side is shown above their lines in the chat. It is
empty by default, and the chat then says "Them" («Співрозмовник»); the
«Study» template sets "Teacher" («Викладач»). Speakers on the other side
are still not told apart: the name labels the channel, not a person. The
requests to Claude keep saying "Them".

Limits: 50 files per space, 100 MB per file, 4,000 characters each for the
description and "about me", 40 for the name of the other side.

## 1.4 Glossary

| Term             | Meaning                                                                 |
|------------------|-------------------------------------------------------------------------|
| space            | A container of materials and settings (§1.3)                            |
| conversation     | One recorded or typed session inside a space                            |
| material         | A file or a pasted text, owned by a space or by a conversation          |
| page             | The unit of original content: a PDF page, a slide, a photo, or a ~600-token part of a text without pages |
| visual page      | A page whose image carries meaning: a diagram, chart, table, scan, photo |
| description      | Text Haiku wrote once about a visual page                               |
| map              | A table of contents Zmist wrote for a file: a line per section and a line per page |
| chunk            | A ~400-token piece of page text in the search index; it points to its page |
| reads in full    | File mode: the whole text sits in the Haiku cache                       |
| searched         | File mode: pages are found by local search per question                 |
| quick answer     | Haiku, 1–2 sentences                                                    |
| detailed answer  | Opus or Sonnet, written from selected original pages                    |
| page selection   | The Haiku step that names which pages the detailed model should read    |
