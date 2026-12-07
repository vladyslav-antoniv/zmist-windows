# 4. Answers

> **Same as Zmist for Mac** — Mac 1.0 spec, `4-answers.md`, word for word.
> «Mac» in the tables means the user's computer; `⌘M` and `⌘J` are the
> quick-answer and detailed-answer keys of §6.2 (`Ctrl+M`, `Ctrl+J` or the
> left-hand keys on Windows).

## 4.1 Quick answer

```
 ⌘M ─ last 5 min + summary ─┬─ (searched files only) local search → 4 pages
                            └─ one Haiku request ─ answer + page tags + SAY: line ─ chat
```

| Step            | What happens                                                              | Where | Target time            |
|-----------------|---------------------------------------------------------------------------|-------|------------------------|
| Recording start | Warm the cache: shared prefix written with a 1-hour TTL                   | Haiku | 2–4 s, in background   |
| Key press       | Take the last 5 minutes of utterances and the rolling summary             | Mac   | under 5 ms             |
| Search          | Only if some files are «searched»: 4 best pages, original text            | Mac   | 20–50 ms               |
| Request         | Cached prefix + conversation + found pages + pending screenshot           | Haiku | first token in 0.5–0.8 s |
| Answer          | Streamed; ends with tags of the pages it used → source chips              | Haiku | ~0.5 s more            |
| Accounting      | `usage` from the end of the stream → `usage_log` → meter                  | Mac   | —                      |

- The answer has two parts: at most 30 words close to the materials, with
  page tags, then a line starting `SAY:` with at most 25 words the user can
  say out loud (`SpokenPart`). The chat shows the second part set apart.
- `max_tokens` 400 (`Budgets.quickAnswerMaxTokens`): a ceiling, not a target.
- The quick model never receives material images — it reads descriptions. The
  one image it may get is a fresh screenshot.
- **Which line a hotkey answers.** Only the lines of the last
  `Budgets.questionLookBack` (60 s) before the newest line count. Of these:
  the other side's last line, if it has at least
  `Budgets.questionMinimumWords` (3) words; else the last line of that length
  by either side; else the other side's last line; else the newest line. An
  older line of the other side never wins over what was said since. With no
  line at all: "I don't see a question — type it."
- **Lines still being said** join the request: Soniox makes a line final a
  second or two after the speaker stops. They are merged in time order, a
  live line already stored — alone or merged into the speaker's line before
  it — is dropped, and they are never written to the database.
- **How an answer ends** (`stop_reason`; also for §4.3):
  - `max_tokens`: the text is kept and saved; the card says "The answer was
    cut short." with «Try again».
  - `refusal`: a failed card, "Claude declined to answer this."
  - `pause_turn`, a tool asked for after the last tool round, or no answer
    text: a failed card, nothing saved.
  - Whatever the end, the tokens billed are written to `usage_log`, page
    selection included: also when the answer was stopped, when a step after
    page selection failed, and when the answer could not be saved. A page
    selection already sent is let finish after «Esc», so its cost is known.
- A second press cancels an unfinished answer, also one still reading the
  conversation: two quick presses send one request.
- An answer that was stopped shows "stopped", never an error.
- «Try again» asks the same question with the same screenshot. On an answer
  cut short it is not "Wider" (§4.3).

## 4.2 Page selection

One Haiku request with the **same cached prefix** as the quick answer and a
different task at the end: name up to 8 pages where the answer is, as tags
(`f1:12,f1:15,f2:4`). `max_tokens` 30. Target 0.6–0.9 s, about $0.001.

- If some files are «searched», the request also carries 30 snippets found by
  local search; Haiku picks pages using them and the map.
- Skipped when a quick answer to the same question was just given: its page
  tags are reused.
- Skipped when all materials fit the page budget (§4.3): every page is sent.

Why Haiku and not vectors alone: "and why did you choose that?" carries no
keyword. A model that has read the whole file and the conversation knows what
"that" is.

## 4.3 Detailed answer

```
 ⌘J ── last 10 min + summary ─ page selection (Haiku) ─┐
                               local search, top 3 ────┴─ union ─ original pages ─ Opus/Sonnet ─ chat
```

1. **Selection** (§4.2).
2. **Safety net.** Local search adds its own 3 best pages.
3. **Assembly.** Original text of the chosen pages; for visual pages also the
   image; the next page too when the text ends mid-sentence or mid-table.
   Ceiling: **~10,000 tokens** of pages. Images are read only for the pages
   chosen; until then a visual page is weighed as its largest render. When a
   chosen page's image file is missing, the page goes as text alone and the
   debug log gets its tag.
4. **Request** to Opus or Sonnet — no `cache_control` anywhere.
5. **Answer**, streamed. Citations become source chips.
6. **At most one tool round**: the model may call `open_pages` or `search`
   once if something is missing.
7. **Work tools.** In a space that turns them on, the request also carries
   Jira, Confluence and Figma as read-only MCP servers (Anthropic's MCP
   connector). Those calls run on Anthropic's side inside the one request,
   so rule 6 does not count them; their results are billed as input. Quick
   answers and page selection never carry them.
   `docs/decisions/2026-12-01-work-tools.md`.

- The answer ends with the same `SAY:` line as §4.1: the conclusion in the
  user's own words.
- `max_tokens` (`Budgets.detailedAnswerMaxTokens(for:)`): Opus 3,000, Sonnet
  1,000. Thinking counts against `max_tokens`, and Opus 5.5 cannot turn it
  off: it runs at effort `low`. Sonnet 5.5 runs `thinking: between_tools` at
  effort `low`.
- Pressing the key again on the same question ("Wider") repeats with up to 20
  pages. It costs about twice as much, so it is a separate deliberate action.
  A question whose answer was cut short is not counted: asking it again is
  not "Wider".

## 4.4 When the answer is not in the materials

The model says so — "the pages I read don't cover this" — and marks anything
further as general knowledge. It never invents a page or a quote: a citation
can only point at text that was sent.

## 4.5 Requests

Quick answer and page selection (Haiku). The prefix is byte-identical in both;
the task goes last.

```
system
  [1] shared instruction (no task)
  [2] space: description · "about me"
  [3] maps of all files (page lines)
  [4] «reads in full» files: page text with tags ⟦f1:12⟧
      ── cache breakpoint 1 · 1 h ──
  [5] materials of this conversation
      ── cache breakpoint 2 · 1 h ──
messages
  [6] rolling summary
  [7] utterances of the last 5 minutes
  [8] pages found by search
  [9] pending screenshot
  [10] task: quick → 1–2 sentences + tags · selection → up to 8 tags
```

Detailed answer (Opus or Sonnet). No cache.

```
system
  instruction for the detailed answer
  space: description · "about me"
messages
  section-level map of the files involved
  rolling summary + utterances of the last 10 minutes
  search_result × N        (citations enabled)
    title:   "Note, p. 15"
    source:  zmist://f1/15
    content: original page text
  image × M                images of the visual pages
  pending screenshot, full quality
  question
tools: open_pages, search   (one round)
mcp_servers + mcp_toolset   (work tools, read tools only, when the space has them on)
```

- Page images travel inside the request as base64. Nothing is uploaded to
  Anthropic for storage. If uploads add more than a second on a real call, the
  Files API is the fallback — a spec change.
- The Haiku cache TTL is 1 hour: pauses between questions are longer than 5
  minutes, and the difference is a fraction of a cent.

## 4.6 Conversation window

- Quick: last 5 minutes verbatim. Detailed: last 10 minutes.
- Everything earlier goes in as a rolling summary that Haiku refreshes in the
  background about every 10 minutes. Each answer reads the conversation from
  the database, so it gets the newest summary. The summary goes in the
  messages, after the cache breakpoints, never in the cached prefix.

## 4.7 Screenshots

- Whole screen with Zmist's own panel cropped out (a switch in Settings,
  screen 17, includes it; off by default), or a region.
  `SCScreenshotManager`.
- Compressed to 1280 px for the quick model; the original goes to the detailed
  one.
- A screenshot goes into the one answer it was taken for. It is taken only
  when that answer's request goes: a key that answers nothing ("no question",
  the daily limit) leaves it waiting. Later requests carry a mention of it
  only after an answer with it has come back.
- The region is taken on the screen it was dragged on, the full screenshot on
  the screen under the mouse; the display is matched by its id, not by
  coordinates. Esc closes the region overlay and reaches nothing else.

## 4.8 Evaluation

The main risk is that selection misses the page. Five safeguards: two
independent selections (Haiku and search), the section map in the request, the
neighbor page, an honest "not found" plus "Wider", and measurement.

Measurement: 30 questions over the fixture files, each with a known answer
page. Release requires the right page among the selected ones in **at least
95%** of cases, and the share of correct answers is tracked separately for
quick and detailed. The file core is not changed without rerunning it.

## 4.9 Why not the alternatives

| Instead of…                                   | Why not                                                              |
|-----------------------------------------------|----------------------------------------------------------------------|
| Answering from a summary                      | A retelling loses numbers and exact wording                          |
| The whole file in an Opus cache               | The write is 2× input price, paid up front on every call, even with no detailed answer |
| Sending the PDF as is                         | Every page goes as text **and** image: ~78 pages ≈ 163k tokens per answer |
| Search only (chunks to the model)             | A chunk without its neighbors loses meaning; cuts tables in half      |
| An agent on the expensive model               | Each tool round pays full input price again and adds seconds          |
| Cloud embeddings                              | A third key, money, and another company holding the user's files      |
