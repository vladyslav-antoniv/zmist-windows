# 7. Costs and limits

> **Same as Zmist for Mac** — Mac 1.0 spec, `7-costs-and-limits.md`, word for
> word. `Pricing.swift` is `Pricing.cs` here, with the same numbers
> (`tests/Golden/` checks them against the Mac file).

## 7.1 Prices

Per million tokens, as read on 2026-12-01. The code reads them from
`Pricing.swift`; this table is for the reader.

| Model                           | Input | Cache write 5 min | Cache write 1 h | Cache read | Output |
|---------------------------------|-------|-------------------|-----------------|------------|--------|
| Haiku 5.5 (prompt ≤ 100k)       | $0.10 | $0.125            | $0.20           | $0.01      | $0.50  |
| Haiku 5.5 (prompt > 100k)       | $0.50 | $0.625            | $1.00           | $0.05      | $2.50  |
| Sonnet 5.5                      | $2    | $2.50             | $4              | $0.10      | $10    |
| Opus 5.5                        | $4    | $5                | $8              | $0.20      | $20    |

Soniox `stt-rt-v6`: $0.12 per hour per stream, billed for every hour the
stream is open, silence included (§2.3 «Billing»). A call has two streams.

## 7.2 What one thing costs (estimates)

| Thing                                         | Cost                    |
|-----------------------------------------------|-------------------------|
| Transcription, one hour of call (2 streams)   | $0.24, silence included |
| Warming the Haiku cache, 50k tokens           | ~$0.01, once per call   |
| Quick answer                                  | ~$0.001                 |
| Page selection                                | ~$0.001                 |
| Detailed answer on Opus                       | ~$0.08, every time      |
| Detailed answer on Sonnet                     | ~$0.04, every time      |
| Describing a visual page                      | ~$0.0002, once per page |

Sonnet is the default detailed model. Opus always thinks before it answers;
its thinking tokens are billed as output and are not in the ~$0.08 above
(`docs/decisions/2026-12-01-thinking-and-effort.md`).

Example: a 38-page note and 40 slides, six detailed answers on Opus — about
$0.50. The same with everything in a 1-hour Opus cache would be about $1.20;
that cache starts to win only past ~36 detailed answers in one call.

## 7.3 Cost meter

- Every request's `usage` is written to `usage_log` and priced from
  `Pricing.swift`. No extra requests are made to count.
- The chat shows the running cost of the conversation; a click opens the
  breakdown: transcription, quick answers, detailed answers, file preparation.
- File weight comes from `count_tokens`, never from a character estimate.
- An answer stopped before its `usage` arrived, or ended by an error from
  Claude, shows "price unknown" on its card: Anthropic may bill it, and the
  meter cannot know. It never shows as free.

## 7.4 Daily limit

- At 80% the meter turns red.
- At 100% one banner appears in the chat: what happens next and two buttons.
  "Yes, double it" doubles the limit until the end of the day. "No" — Zmist
  stays silent until tomorrow; recording continues.
