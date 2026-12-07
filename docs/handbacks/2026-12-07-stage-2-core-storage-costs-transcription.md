# Handback — stage 2, Core: storage, costs, transcription

Branch `stage-2-core-storage-costs-transcription`. Contract:
`docs/contracts/stage-2-core-storage-costs-transcription.md`.

## What changed

- The database: the Mac's four migrations with the Mac's SQL, every record,
  the stores for spaces, conversations, utterances and usage.
- Costs: `Money`, `Pricing`, `Budgets`, the daily limit, the cost ledger.
- Settings in a JSON file; the key vault interface; the debug log.
- Soniox: start request, ping, reconnect with the 60-second resend buffer, a
  new stream on refusal, finalize, end frame, finish timeout, 300-minute
  rollover. `ClientWebSocket` behind an interface.
- The voice-activity gate, utterance assembly, the transcript recorder, the
  rolling summary schedule, echo detection and the recording session with
  loudspeaker muting.
- The JSON writer that produces the Mac's bytes.
- Golden files from the Mac (`tests/Golden/mac`) with a README on how to
  regenerate them.
- CI: LF line endings everywhere (`.gitattributes`); failed tests become an
  annotation readable without a token.

## Status, three levels

| Item | Verified by tests | Built on Windows in CI | Run on a real computer |
|------|-------------------|------------------------|------------------------|
| 122 Core tests (ported Mac tests, golden comparisons, new ones) | yes — macOS locally and in CI, Windows in CI | yes | — |
| Tests go red on broken code | checked for 8 changes: encoder escaping, a schema column, the 401 handling, the resend cap, loudspeaker muting, the call-audio banner, a budget, closing a stream when its source fails | — | — |
| `ClientWebSocketConnector` against the real Soniox | no (no network in tests) | yes | **never** |

CI: <https://github.com/vladyslav-antoniv/zmist-windows/actions/runs/47828681501>
(the first run of the branch failed on Windows only: Git turned `\n` into
`\r\n` in the golden files; fixed by `.gitattributes`).

## What Vladyslav must check himself

1. `docs/decisions/2026-12-07-core-port-choices.md`: actors became a serial
   executor, the database one serialized connection, settings a JSON file.
2. The first real call (stage 5 probe and stage 6 app) is the first time the
   Soniox client talks to Soniox from C#.

## Assumptions

- The Mac test `vectorSearchReturnsTheNearestChunk` moves to stage 4 with the
  search code.
- The controller-level recording tests (`RecordingController`,
  `ConversationModel`) move to stage 6 with the view models; the same
  behaviors are tested here on `RecordingSession`.
