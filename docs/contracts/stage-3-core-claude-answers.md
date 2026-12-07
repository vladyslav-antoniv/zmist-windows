# Stage 3 contract — Core: Claude and answers

Ports the Mac modules `Claude`, `Networking`, `Answers` (except the file-core
parts of `MaterialAnswers`, which come with stage 4), `Export`, and the view
models that drive a recording (`RecordingController`, `ConversationModel`).

```
 key press ─ AnswerCoordinator ─┬─ quick: HaikuPromptLayout ───────────────┐
                                └─ detailed: materials (stage 4) ─ Detailed ┴─ ClaudeRequestEncoder ─ ClaudeClient ─ SSE ─ ClaudeStreamDecoder ─ card
                                                                                                                       └─ usage_log (every billed request)
```

## Types (in the code)

| Mac | C# |
|-----|----|
| `HTTPTransport`, `URLSessionTransport` | `Networking/IHttpTransport`, `HttpClientTransport` |
| `ClaudeRequest`, `ContentBlock`, `ClaudeRequestEncoder`, `ThinkingPolicy` | `Claude/*`; the encoder writes the Mac's bytes |
| `ClaudeStreamDecoder`, `ClaudeErrorMapping`, `ClaudeClient`, `RequestGuard` | `Claude/*` |
| `Prompts`, `PreparationPrompts`, `HaikuPromptLayout`, `DetailedPromptLayout` | `Answers/*`, word for word |
| `ConversationWindow`, `SpokenPart`, `PageTagParser`, `AnswerTools` | `Answers/*` |
| `AnswerCoordinator`, `AnswerEnvironment`, `CacheWarmer`, `HaikuSummaryWriter`, `AfterCallSummarizer` | `Answers/*` |
| `MaterialAnswerSource` (protocol) | `Answers/IMaterialAnswerSource`; its implementation in stage 4 |
| `ConversationExport`, `ConversationText` | `Export/*`; labels passed in, English by default |
| `RecordingController`, `ConversationModel` | `Transcript/*`; state behind a lock, a `Changed` event for the window |

Not ported: work tools (`mcp_servers` in the request), as decided in
`docs/decisions/2026-12-07-deferred.md`.

## Tests

| Group | Bug each catches |
|-------|------------------|
| Request guard | a breakpoint on Opus or Sonnet; a Haiku request over 100,000 tokens sent; counted weights ignored |
| Encoder | `cache_control` on a detailed request; wrong TTL or thinking; unstable bytes |
| Decoder | usage split by TTL lost; a stream without usage read as free; a cache write on the detailed model accepted; citations, thinking or tool use dropped; a mid-stream overload untyped |
| Client | refusals retried; a spend cap taken for a rate limit; more than one retry; a retry after text reached the user; a broken stream taken for an answer; the key outside the header; a request without a key; `count_tokens` |
| Coordinator | stream, store and bill; no line → nothing sent; cut at `max_tokens`; refusal; end without text; live lines; typed question; a second press cancels; failure cards; «Answer with Sonnet»; quick and detailed side by side; no cache on the detailed model; daily limit; unknown spend keeps answers off |
| Billing | a selection paid before a later failure; an answer that cannot be saved; «Try again» on a cut answer is not "Wider"; the same question again is "Wider"; two presses → one request; the rolling summary is read; a tool round |
| Question, window, tags, spoken part | every rule of 1.0 spec §4.1 «Which line a hotkey answers» and the two-part answer |
| Summary | written, stored, billed; not over the limit; nothing said; the newest part |
| Export | both formats byte for byte; a gone conversation; both copies |
| Recording | scripted call; channel cannot start; nothing starts; second start; second recording; other side's name; stop while starting |
| Guardrail | a whole call without a key press sends no answer request; «Record only» sends nothing; a prefix too small is not warmed |
| Edge cases, floating panel | silence hint; echo; share-a-window once; what the prompter shows |
| Golden | every prompt word for word; every Haiku request, both detailed requests and a tool round byte for byte; the Mac's own quick and selection prefixes are identical |

## Done when

All Core tests green on macOS and Windows CI; the requests and the export
match `tests/Golden/mac` byte for byte; each new kind of test checked by
breaking the code.
