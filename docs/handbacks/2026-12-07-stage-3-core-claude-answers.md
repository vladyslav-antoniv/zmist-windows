# Handback — stage 3, Core: Claude and answers

Branch `stage-3-core-claude-answers`. Contract:
`docs/contracts/stage-3-core-claude-answers.md`.

## What changed

- The Claude client over `HttpClient`: request guard (no cache on Opus or
  Sonnet, Haiku under 100,000 tokens), the Mac's request bytes, the stream
  decoder (usage by TTL, citations, thinking, tool use, typed errors), one
  automatic retry only before any text.
- Prompts word for word; the Haiku layout whose prefix is byte-identical
  between quick answer, page selection and warm-up; the detailed layout
  without any cache.
- The answer coordinator: question choice, live lines, typed questions, a
  second press cancels, failure cards, «Answer with Sonnet», "Wider", one tool
  round, the daily limit, billing of every request including failed and
  stopped ones.
- Rolling summary writer, cache warm-up, after-call summary, the JSON export
  and the two copies.
- The recording controller and the conversation model, in Core, so the
  key-press guardrail is tested on macOS.

## Status, three levels

| Item | Verified by tests | Built on Windows in CI | Run on a real computer |
|------|-------------------|------------------------|------------------------|
| 267 Core tests | yes — macOS and Windows CI | yes | — |
| Requests and export equal to the Mac's golden files, byte for byte | yes | — | — |
| Tests go red on broken code | checked for 15 changes (prompt word, TTL, thinking setting, cancel on second press, billing of a failed ending, retry after text, cache-write check, Haiku ceiling, export date, daily limit, question choice, warm-up in Record only, warm-up size, echo) | — | — |
| `HttpClientTransport` against the real Claude API | no (no network in tests) | yes | **never** |

CI: <https://github.com/vladyslav-antoniv/zmist-windows/actions/runs/47832011021>.
The first run of the branch failed on Windows only. The likely cause was the
double-press test: it queued its two presses on two threads, so their order
depended on the thread pool. It now queues them in order, as the Mac's main
actor does. The failure report could not name the test (the runner coloured
its output); it now strips colour and writes one annotation per test.

## What Vladyslav must check himself

1. `docs/decisions/2026-12-07-core-port-choices.md` «Stage 3»: view models in
   Core, `ReadingMode` instead of `FileMode`, export labels passed in.
2. The first real answer (stage 6 app) is the first request to Claude from C#.

## Assumptions

- Work tools are not in the request (`docs/decisions/2026-12-07-deferred.md`).
